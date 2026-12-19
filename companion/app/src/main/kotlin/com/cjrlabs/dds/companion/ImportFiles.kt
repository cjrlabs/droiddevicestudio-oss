package com.cjrlabs.dds.companion

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import java.io.File
import java.io.FileNotFoundException

/**
 * vCard files the PC hands to the phone's Contacts app. The Contacts app has no storage permission, so the file
 * can't sit in /sdcard: the PC writes it through [CompanionProvider] (`content write`, DUMP-guarded) into the
 * companion's private folder, and [ImportActivity] grants the Contacts app read access to exactly that file.
 */
internal object ImportFiles {
    const val AUTHORITY = "com.cjrlabs.dds.companion.files"
    private val NAME = Regex("[A-Za-z0-9-]{1,64}\\.vcf")
    private const val MAX_AGE_MS = 24L * 60 * 60 * 1000

    fun file(context: Context, name: String?): File? =
        if (name != null && NAME.matches(name)) File(File(context.filesDir, "import"), name) else null

    fun uri(name: String): Uri = Uri.parse("content://$AUTHORITY/import/$name")

    /** For writing a new file; older imports (a day) are cleaned up on the way. */
    fun openForWrite(context: Context, name: String?): ParcelFileDescriptor {
        val file = file(context, name) ?: throw FileNotFoundException("Bad name: $name")
        file.parentFile?.let { dir ->
            dir.mkdirs()
            dir.listFiles()?.filter { System.currentTimeMillis() - it.lastModified() > MAX_AGE_MS }?.forEach { it.delete() }
        }
        return ParcelFileDescriptor.open(
            file,
            ParcelFileDescriptor.MODE_WRITE_ONLY or ParcelFileDescriptor.MODE_CREATE or ParcelFileDescriptor.MODE_TRUNCATE,
        )
    }
}

/** Read-only, not exported: only apps that got a URI grant from [ImportActivity] can open a file. */
class ImportFilesProvider : ContentProvider() {
    override fun onCreate(): Boolean = true

    private fun fileOf(uri: Uri): File? {
        val segments = uri.pathSegments
        if (segments.size != 2 || segments[0] != "import") return null
        return ImportFiles.file(requireContext(), segments[1])?.takeIf { it.isFile }
    }

    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        if (mode != "r") throw SecurityException("Read only")
        val file = fileOf(uri) ?: throw FileNotFoundException(uri.toString())
        return ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY)
    }

    override fun getType(uri: Uri): String = "text/x-vcard"

    /** Name and size, as importers ask for them (OpenableColumns). */
    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor {
        val file = fileOf(uri) ?: throw FileNotFoundException(uri.toString())
        val cursor = MatrixCursor(arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE))
        cursor.addRow(arrayOf<Any>(file.name, file.length()))
        return cursor
    }

    override fun insert(uri: Uri, values: ContentValues?): Uri? = throw UnsupportedOperationException()

    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?): Int = throw UnsupportedOperationException()

    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?): Int = throw UnsupportedOperationException()
}

/**
 * Started by the PC (`am start -n …/.ImportActivity --es name X.vcf`, DUMP-guarded): opens the vCard in the phone's
 * Contacts app with read access to that one file, then closes. The user picks the account and confirms on the phone.
 */
class ImportActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val name = intent.getStringExtra("name")
        if (ImportFiles.file(this, name)?.isFile == true) {
            val view = Intent(Intent.ACTION_VIEW)
                .setDataAndType(ImportFiles.uri(name!!), "text/x-vcard")
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            try {
                startActivity(view)
            } catch (_: ActivityNotFoundException) {
                // No Contacts app that imports vCards; the PC tells the user.
            }
        }
        finish()
    }
}
