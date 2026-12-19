package com.cjrlabs.dds.wipe

import android.app.admin.DeviceAdminReceiver
import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.pm.PackageManager
import android.database.Cursor
import android.net.Uri
import android.os.Bundle
import org.json.JSONObject

/** Device admin with only the wipe-data policy; active only between the PC's "dpm set-active-admin" and the erase. */
class WipeAdminReceiver : DeviceAdminReceiver()

/**
 * The PC talks to this helper only through `content call` (adb shell holds DUMP):
 * `wipe` with the argument `erase-everything`, `admin/remove`, `admin/state`.
 * Answers are JSON in the bundle key "json", like the companion's.
 */
class WipeProvider : ContentProvider() {

    override fun onCreate() = true

    override fun call(method: String, arg: String?, extras: Bundle?): Bundle {
        val context = requireContext()
        if (context.checkCallingPermission(android.Manifest.permission.DUMP) != PackageManager.PERMISSION_GRANTED) {
            throw SecurityException("PC only")
        }

        val result = when (method) {
            "wipe" -> if (arg == "erase-everything") wipe(context) else JSONObject().put("ok", false).put("error", "unconfirmed")
            "admin/remove" -> remove(context)
            "admin/state" -> JSONObject().put("admin", dpm(context).isAdminActive(component(context)))
            else -> throw IllegalArgumentException("Unknown method $method")
        }

        return Bundle().apply { putString("json", result.toString()) }
    }

    /**
     * wipeData, not wipeDevice: with targetSdk 33 Android still treats it as the old call, which erases the whole
     * phone. Where Android refuses anyway, the role is given up at once and the PC offers the reset in the settings.
     */
    @Suppress("DEPRECATION")
    private fun wipe(context: Context): JSONObject {
        if (!dpm(context).isAdminActive(component(context))) {
            return JSONObject().put("ok", false).put("error", "not_admin")
        }

        return try {
            dpm(context).wipeData(0)
            // Usually not reached: the phone restarts into the reset.
            JSONObject().put("ok", true)
        } catch (e: RuntimeException) {
            // SecurityException / IllegalStateException: not allowed for this admin on this phone.
            android.util.Log.w("DdsWipe", "wipeData refused", e)
            remove(context)
            JSONObject().put("ok", false).put("error", "not_allowed").put("detail", "${e.javaClass.simpleName}: ${e.message.orEmpty()}")
        }
    }

    private fun remove(context: Context): JSONObject {
        if (dpm(context).isAdminActive(component(context))) {
            dpm(context).removeActiveAdmin(component(context))
        }

        return JSONObject().put("ok", true)
    }

    private fun dpm(context: Context) = context.getSystemService(DevicePolicyManager::class.java)

    private fun component(context: Context) = ComponentName(context, WipeAdminReceiver::class.java)

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor? = null

    override fun getType(uri: Uri): String? = null

    override fun insert(uri: Uri, values: ContentValues?): Uri? = throw UnsupportedOperationException()

    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?): Int = throw UnsupportedOperationException()

    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?): Int = throw UnsupportedOperationException()
}
