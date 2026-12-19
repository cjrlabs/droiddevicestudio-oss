package com.cjrlabs.dds.companion

import android.content.ContentUris
import android.content.Context
import android.database.MatrixCursor
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.ContactsContract.CommonDataKinds.Email
import android.provider.ContactsContract.CommonDataKinds.Organization
import android.provider.ContactsContract.CommonDataKinds.Phone
import android.provider.ContactsContract.Contacts
import android.provider.ContactsContract.Data
import android.provider.ContactsContract.RawContacts
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream

/**
 * Contacts as Android's Contacts app shows them: one entry per (aggregated) contact, with the phone numbers and
 * e-mail addresses of all its accounts merged. Needs READ_CONTACTS, which the PC grants over adb.
 */
internal class ContactsReader(private val context: Context) {

    /** One row per contact: {"id","n","s","ph","o"?,"p":[{"v","t","l"?}],"e":[…],"a":["com.google",…]}. */
    fun list(cursor: MatrixCursor) {
        val resolver = context.contentResolver
        val contacts = LinkedHashMap<Long, JSONObject>()
        resolver.query(
            Contacts.CONTENT_URI,
            arrayOf(Contacts._ID, Contacts.DISPLAY_NAME_PRIMARY, Contacts.STARRED, Contacts.PHOTO_ID),
            null, null, Contacts.SORT_KEY_PRIMARY,
        )?.use { c ->
            while (c.moveToNext()) {
                contacts[c.getLong(0)] = JSONObject()
                    .put("id", c.getLong(0))
                    .put("n", c.getString(1).orEmpty())
                    .put("s", c.getInt(2) == 1)
                    .put("ph", !c.isNull(3) && c.getLong(3) > 0)
                    .put("p", JSONArray())
                    .put("e", JSONArray())
                    .put("a", JSONArray())
            }
        }

        // Which accounts a contact lives in (Google, Samsung, SIM, WhatsApp …).
        resolver.query(
            RawContacts.CONTENT_URI,
            arrayOf(RawContacts.CONTACT_ID, RawContacts.ACCOUNT_TYPE),
            "${RawContacts.DELETED} = 0", null, null,
        )?.use { c ->
            while (c.moveToNext()) {
                val contact = contacts[c.getLong(0)] ?: continue
                addUnique(contact.getJSONArray("a"), c.getString(1) ?: LOCAL_ACCOUNT)
            }
        }

        val seen = HashMap<Long, MutableSet<String>>()
        resolver.query(
            Data.CONTENT_URI,
            arrayOf(Data.CONTACT_ID, Data.MIMETYPE, Data.DATA1, Data.DATA2, Data.DATA3),
            "${Data.MIMETYPE} IN (?,?,?)",
            arrayOf(Phone.CONTENT_ITEM_TYPE, Email.CONTENT_ITEM_TYPE, Organization.CONTENT_ITEM_TYPE),
            "${Data.IS_PRIMARY} DESC",
        )?.use { c ->
            while (c.moveToNext()) {
                val id = c.getLong(0)
                val contact = contacts[id] ?: continue
                val value = c.getString(2)?.trim().orEmpty()
                if (value.isEmpty()) continue
                val keys = seen.getOrPut(id) { HashSet() }
                when (c.getString(1)) {
                    Phone.CONTENT_ITEM_TYPE ->
                        // The same number from WhatsApp and Google, written differently: show it once.
                        if (keys.add("p:" + value.filter { it.isDigit() || it == '+' })) {
                            contact.getJSONArray("p").put(item(value, c.getInt(3), c.getString(4)))
                        }
                    Email.CONTENT_ITEM_TYPE ->
                        if (keys.add("e:" + value.lowercase())) {
                            contact.getJSONArray("e").put(item(value, c.getInt(3), c.getString(4)))
                        }
                    Organization.CONTENT_ITEM_TYPE ->
                        if (!contact.has("o")) contact.put("o", value)
                }
            }
        }

        for (contact in contacts.values) {
            cursor.addRow(arrayOf(contact.toString()))
        }
    }

    /** {"id","t":"<base64 JPEG>"} for each contact that has a photo; longest side at most [size]. */
    fun photos(cursor: MatrixCursor, ids: List<Long>, size: Int) {
        for (id in ids) {
            val bitmap = runCatching { photo(id, size) }.getOrNull() ?: continue
            val jpeg = ByteArrayOutputStream()
            bitmap.compress(Bitmap.CompressFormat.JPEG, 85, jpeg)
            bitmap.recycle()
            cursor.addRow(arrayOf(JSONObject().put("id", id).put("t", Base64.encodeToString(jpeg.toByteArray(), Base64.NO_WRAP)).toString()))
        }
    }

    /**
     * {"id","v":"BEGIN:VCARD…"}: Android's own vCard export of each contact (the same the Contacts app shares), with
     * all fields of all its accounts and the photo.
     */
    fun vcards(cursor: MatrixCursor, ids: List<Long>) {
        val resolver = context.contentResolver
        for (id in ids) {
            val vcard = runCatching {
                val lookup = Contacts.getLookupUri(resolver, ContentUris.withAppendedId(Contacts.CONTENT_URI, id))
                    ?.pathSegments?.getOrNull(2) ?: return@runCatching null
                resolver.openAssetFileDescriptor(Uri.withAppendedPath(Contacts.CONTENT_VCARD_URI, Uri.encode(lookup)), "r")
                    ?.use { it.createInputStream().use { input -> input.readBytes() } }
                    ?.toString(Charsets.UTF_8)
            }.getOrNull()
            if (!vcard.isNullOrBlank()) {
                cursor.addRow(arrayOf(JSONObject().put("id", id).put("v", vcard).toString()))
            }
        }
    }

    private fun photo(id: Long, size: Int): Bitmap? {
        val uri = ContentUris.withAppendedId(Contacts.CONTENT_URI, id)
        val raw = Contacts.openContactPhotoInputStream(context.contentResolver, uri, false)
            ?.use { BitmapFactory.decodeStream(it) } ?: return null
        val scale = size.toFloat() / maxOf(raw.width, raw.height)
        if (scale >= 1f) return raw
        val scaled = Bitmap.createScaledBitmap(raw, maxOf(1, (raw.width * scale).toInt()), maxOf(1, (raw.height * scale).toInt()), true)
        if (scaled != raw) raw.recycle()
        return scaled
    }

    private fun item(value: String, type: Int, label: String?): JSONObject {
        val item = JSONObject().put("v", value).put("t", type)
        if (!label.isNullOrBlank()) item.put("l", label)
        return item
    }

    private fun addUnique(array: JSONArray, value: String) {
        for (i in 0 until array.length()) {
            if (array.getString(i) == value) return
        }
        array.put(value)
    }

    companion object {
        /** Raw contacts without an account: "on the phone" (stock Android). */
        const val LOCAL_ACCOUNT = "local"
    }
}
