package com.cjrlabs.dds.companion

import android.content.ContentProvider
import android.content.ContentUris
import android.content.ContentValues
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.database.Cursor
import android.database.MatrixCursor
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.media.MediaMetadataRetriever
import android.graphics.Canvas
import android.net.Uri
import android.os.Build
import android.os.ParcelFileDescriptor
import android.provider.MediaStore
import android.util.Base64
import android.util.Size
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.FileNotFoundException

/**
 * The PC's door into the companion: `adb shell content query --uri content://com.cjrlabs.dds.companion/<path>`.
 * Read-only, guarded by DUMP in the manifest (adb shell and system only).
 *
 * Every row has a single column "json" holding one compact JSON object, so `content query` prints
 * `Row: N json={...}` and the PC never has to split on commas that may appear in app labels.
 *
 * Paths (protocol 1):
 * - `info`: {"protocol":1,"versionCode":N,"sdk":N}
 * - `apps`: one row per installed package of this user: {"p":"com.x","l":"Label"}
 * - `apps/icons?size=N`: as `apps`, plus "i": the launcher icon as base64 PNG, N×N pixels (default 96)
 * - `media/thumbs?kind=image|video&ids=1,2,3&size=N`: one row per MediaStore id that has a thumbnail:
 *   {"id":1,"t":"<base64 JPEG>"}, longest side at most N pixels (default 256; at most 512, 2048 for a single id). Missing or unreadable items are left
 *   out. Needs the media read permission, which the PC grants over adb ("pm grant").
 * - `contacts`: one row per contact (see [ContactsReader.list]). Needs READ_CONTACTS (granted by the PC).
 * - `contacts/photos?ids=1,2&size=N`: {"id","t":"<base64 JPEG>"} for contacts with a photo.
 * - `contacts/vcard?ids=1,2`: {"id","v":"<vCard>"}, Android's own export of each contact.
 * - `hardware`: {"cameras":[{"id","front","w","h"}],"wifi":["11ac",…]} ([HardwareReader.hardware]).
 * - `storage/speed?mb=N`: sequential write/read test, {"write","read","mb"} in MB/s, or {"error":"space"}
 *   ([HardwareReader.speedTest]; N from 64 to 1024, default 256).
 * - `location`: the virtual location ([MockLocationService]): {"active":true,"lat":…,"lon":…} or
 *   {"active":false,"error":"not_allowed"|"invalid"} (no "error" when it was simply stopped).
 *
 * Writing (`content write`): `import/<name>.vcf` stores a vCard for [ImportActivity].
 */
class CompanionProvider : ContentProvider() {

    override fun onCreate(): Boolean = true

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor {
        val cursor = MatrixCursor(arrayOf(COLUMN))
        when (uri.pathSegments.joinToString("/")) {
            "info" -> cursor.addRow(arrayOf(info().toString()))
            "location" -> cursor.addRow(arrayOf(MockLocationService.state.toString()))
            "apps" -> apps(cursor, iconSize = null)
            "apps/icons" -> apps(cursor, iconSize = (uri.getQueryParameter("size")?.toIntOrNull() ?: 96).coerceIn(16, 256))
            "media/thumbs" -> {
                val ids = uri.getQueryParameter("ids").orEmpty().split(',').mapNotNull { it.trim().toLongOrNull() }.take(MAX_THUMBS)
                // One picture for the full-screen view may be big; many stay small (shell output around a megabyte).
                val max = if (ids.size == 1) MAX_SINGLE_SIZE else 512
                thumbnails(
                    cursor,
                    video = uri.getQueryParameter("kind") == "video",
                    ids = ids,
                    size = (uri.getQueryParameter("size")?.toIntOrNull() ?: 256).coerceIn(32, max),
                )
            }
            "contacts" -> ContactsReader(requireContext()).list(cursor)
            "contacts/photos" -> ContactsReader(requireContext()).photos(
                cursor,
                ids(uri).take(MAX_THUMBS),
                (uri.getQueryParameter("size")?.toIntOrNull() ?: 96).coerceIn(32, 512),
            )
            "hardware" -> cursor.addRow(arrayOf(HardwareReader(requireContext()).hardware().toString()))
            "storage/speed" -> cursor.addRow(arrayOf(HardwareReader(requireContext()).speedTest(
                (uri.getQueryParameter("mb")?.toIntOrNull() ?: 256).coerceIn(64, 1024),
            ).toString()))
            "contacts/vcard" -> ContactsReader(requireContext()).vcards(cursor, ids(uri).take(MAX_VCARDS))
            else -> throw IllegalArgumentException("Unknown path: ${uri.path}")
        }
        return cursor
    }

    private fun ids(uri: Uri) = uri.getQueryParameter("ids").orEmpty().split(',').mapNotNull { it.trim().toLongOrNull() }

    /** Only for writing import files; the manifest requires DUMP for writes. */
    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        val segments = uri.pathSegments
        if (segments.size != 2 || segments[0] != "import" || !mode.startsWith("w")) {
            throw FileNotFoundException(uri.toString())
        }
        return ImportFiles.openForWrite(requireContext(), segments[1])
    }

    private fun info() = JSONObject()
        .put("protocol", PROTOCOL)
        .put("versionCode", versionCode())
        .put("sdk", Build.VERSION.SDK_INT)

    private fun apps(cursor: MatrixCursor, iconSize: Int?) {
        val pm = requireContext().packageManager
        for (app in installedApps(pm)) {
            val row = JSONObject()
                .put("p", app.packageName)
                .put("l", app.loadLabel(pm).toString())
            if (iconSize != null) {
                // One broken icon must not cost the whole list.
                runCatching { row.put("i", iconPng(pm, app, iconSize)) }
            }
            cursor.addRow(arrayOf(row.toString()))
        }
    }

    @Suppress("DEPRECATION")
    private fun installedApps(pm: PackageManager): List<ApplicationInfo> =
        if (Build.VERSION.SDK_INT >= 33) {
            pm.getInstalledApplications(PackageManager.ApplicationInfoFlags.of(0))
        } else {
            pm.getInstalledApplications(0)
        }

    private fun iconPng(pm: PackageManager, app: ApplicationInfo, size: Int): String {
        val drawable = app.loadIcon(pm)
        val bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        drawable.setBounds(0, 0, size, size)
        drawable.draw(Canvas(bitmap))
        val png = ByteArrayOutputStream()
        bitmap.compress(Bitmap.CompressFormat.PNG, 100, png)
        bitmap.recycle()
        return Base64.encodeToString(png.toByteArray(), Base64.NO_WRAP)
    }

    private fun thumbnails(cursor: MatrixCursor, video: Boolean, ids: List<Long>, size: Int) {
        for (id in ids) {
            // One broken file must not cost the whole page.
            // Above the thumbnail sizes (the full-screen view), MediaStore's cached thumbnails are too small
            // (Samsung: 270 × 660 for a 1080 × 2640 photo): decode the original instead.
            val bitmap = (if (size > 512) runCatching { large(video, id, size) }.getOrNull() else null)
                ?: runCatching { thumbnail(video, id, size) }.getOrNull() ?: continue
            val jpeg = ByteArrayOutputStream()
            bitmap.compress(Bitmap.CompressFormat.JPEG, 85, jpeg)
            bitmap.recycle()
            cursor.addRow(arrayOf(JSONObject().put("id", id).put("t", Base64.encodeToString(jpeg.toByteArray(), Base64.NO_WRAP)).toString()))
        }
    }

    /**
     * The original, decoded at most [size] pixels on the long side: ImageDecoder (Android 9+) reads HEIC too, turns
     * the picture upright (EXIF) and scales while decoding. Videos: one frame from the middle.
     */
    private fun large(video: Boolean, id: Long, size: Int): Bitmap? {
        val resolver = requireContext().contentResolver
        val base = if (video) MediaStore.Video.Media.EXTERNAL_CONTENT_URI else MediaStore.Images.Media.EXTERNAL_CONTENT_URI
        val uri = ContentUris.withAppendedId(base, id)
        if (video) {
            val retriever = MediaMetadataRetriever()
            try {
                retriever.setDataSource(requireContext(), uri)
                val duration = retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0L
                val frame = retriever.getFrameAtTime(duration * 500, MediaMetadataRetriever.OPTION_CLOSEST_SYNC) ?: return null
                return fit(frame, size)
            } finally {
                retriever.release()
            }
        }

        if (Build.VERSION.SDK_INT >= 28) {
            return ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver, uri)) { decoder, info, _ ->
                decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
                val scale = size.toFloat() / maxOf(info.size.width, info.size.height)
                if (scale < 1f) {
                    decoder.setTargetSize(maxOf(1, (info.size.width * scale).toInt()), maxOf(1, (info.size.height * scale).toInt()))
                }
            }
        }

        // Android 7/8: BitmapFactory, in steps of two (no EXIF turning here).
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= size) sample *= 2
        val decoded = resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample }) }
        return decoded?.let { fit(it, size) }
    }

    private fun fit(raw: Bitmap, size: Int): Bitmap {
        val scale = size.toFloat() / maxOf(raw.width, raw.height)
        if (scale >= 1f) return raw
        val scaled = Bitmap.createScaledBitmap(raw, maxOf(1, (raw.width * scale).toInt()), maxOf(1, (raw.height * scale).toInt()), true)
        if (scaled != raw) raw.recycle()
        return scaled
    }

    @Suppress("DEPRECATION")
    private fun thumbnail(video: Boolean, id: Long, size: Int): Bitmap? {
        val resolver = requireContext().contentResolver
        val raw = if (Build.VERSION.SDK_INT >= 29) {
            val base = if (video) MediaStore.Video.Media.EXTERNAL_CONTENT_URI else MediaStore.Images.Media.EXTERNAL_CONTENT_URI
            resolver.loadThumbnail(ContentUris.withAppendedId(base, id), Size(size, size), null)
        } else if (video) {
            MediaStore.Video.Thumbnails.getThumbnail(resolver, id, MediaStore.Video.Thumbnails.MINI_KIND, null)
        } else {
            MediaStore.Images.Thumbnails.getThumbnail(resolver, id, MediaStore.Images.Thumbnails.MINI_KIND, null)
        } ?: return null

        // loadThumbnail may hand back more than asked for; keep the transfer small.
        val scale = size.toFloat() / maxOf(raw.width, raw.height)
        if (scale >= 1f) return raw
        val scaled = Bitmap.createScaledBitmap(raw, maxOf(1, (raw.width * scale).toInt()), maxOf(1, (raw.height * scale).toInt()), true)
        if (scaled != raw) raw.recycle()
        return scaled
    }

    @Suppress("DEPRECATION")
    private fun versionCode(): Long {
        val context = requireContext()
        val info = context.packageManager.getPackageInfo(context.packageName, 0)
        return if (Build.VERSION.SDK_INT >= 28) info.longVersionCode else info.versionCode.toLong()
    }

    override fun getType(uri: Uri): String? = null

    override fun insert(uri: Uri, values: ContentValues?): Uri? = throw UnsupportedOperationException()

    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?): Int = throw UnsupportedOperationException()

    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?): Int = throw UnsupportedOperationException()

    private companion object {
        /** Bump when a path or field changes meaning; the PC refuses a protocol it doesn't know. */
        const val PROTOCOL = 1
        const val COLUMN = "json"

        /** Per call; keeps the shell output (base64) around a megabyte. */
        const val MAX_THUMBS = 60

        /** The full-screen view on the PC: sharp on a 1440p screen, about 1 MB as base64. */
        const val MAX_SINGLE_SIZE = 2048

        /** vCards with photos can be large; 20 per call stays around a megabyte. */
        const val MAX_VCARDS = 20
    }
}
