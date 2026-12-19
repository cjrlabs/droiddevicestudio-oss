package com.cjrlabs.dds.companion

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.database.Cursor
import android.net.Uri
import android.os.Build
import java.io.File

/**
 * The way in for phones whose system lacks the shell's `content` command (AYN Thor: content.jar removed).
 * `am broadcast -n com.cjrlabs.dds.companion/.ShellReceiver --es op query --es uri … --es id …` runs the query here
 * and writes the rows, in the exact format `content query` prints, to `<external files>/out/<id>.txt`. The PC reads
 * the file in the same shell call and deletes it. Guarded by DUMP like the provider (adb shell and system only).
 *
 * Only on Android 11+: from there on, Android/data of an app is private to it (and the shell); before, other apps
 * with storage access could read the answer while it exists.
 *
 * Extras:
 * - `op=query`: `uri` (any content URI the companion may read: its own provider, MediaStore), optional
 *   `projection` ("a:b:c").
 * - `op=import`: `name`: moves `<external files>/in/<name>` into the vCard import folder ([ImportFiles]); answers
 *   "dds-ok".
 */
class ShellReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent) {
        if (Build.VERSION.SDK_INT < 30) return
        val id = intent.getStringExtra("id")?.takeIf { ID.matches(it) } ?: return
        val out = File(context.getExternalFilesDir("out") ?: return, "$id.txt")
        val text = runCatching {
            when (intent.getStringExtra("op")) {
                "query" -> query(context, Uri.parse(intent.getStringExtra("uri") ?: return), intent.getStringExtra("projection"))
                "import" -> import(context, intent.getStringExtra("name"))
                else -> "Error: unknown op"
            }
        }.getOrElse { "Error: ${it.javaClass.simpleName}: ${it.message}" }

        val temp = File(out.parentFile, "$id.tmp")
        temp.writeText(text)
        temp.renameTo(out)
    }

    private fun query(context: Context, uri: Uri, projection: String?): String {
        val columns = projection?.split(':')?.filter { it.isNotEmpty() }?.toTypedArray()
        val cursor = context.contentResolver.query(uri, columns, null, null, null) ?: return "No result found.\n"
        return cursor.use { format(it) }
    }

    /** As frameworks/base/cmds/content prints it: "Row: N a=1, b=text, c=NULL". */
    private fun format(cursor: Cursor): String {
        if (!cursor.moveToFirst()) return "No result found.\n"
        val text = StringBuilder()
        var row = 0
        do {
            text.append("Row: ").append(row++).append(' ')
            for (i in 0 until cursor.columnCount) {
                if (i > 0) text.append(", ")
                text.append(cursor.getColumnName(i)).append('=').append(
                    when (cursor.getType(i)) {
                        Cursor.FIELD_TYPE_NULL -> "NULL"
                        Cursor.FIELD_TYPE_INTEGER -> cursor.getLong(i).toString()
                        Cursor.FIELD_TYPE_FLOAT -> cursor.getDouble(i).toString()
                        Cursor.FIELD_TYPE_BLOB -> "BLOB"
                        else -> cursor.getString(i)
                    },
                )
            }
            text.append('\n')
        } while (cursor.moveToNext())
        return text.toString()
    }

    private fun import(context: Context, name: String?): String {
        val target = ImportFiles.file(context, name) ?: return "Error: bad name"
        val source = File(context.getExternalFilesDir("in") ?: return "Error: no storage", target.name)
        ImportFiles.openForWrite(context, name).use { pfd ->
            ParcelOut(pfd).use { out -> source.inputStream().use { it.copyTo(out) } }
        }
        source.delete()
        return "dds-ok\n"
    }

    private class ParcelOut(pfd: android.os.ParcelFileDescriptor) : java.io.FileOutputStream(pfd.fileDescriptor)

    private companion object {
        val ID = Regex("[A-Za-z0-9]{8,64}")
    }
}
