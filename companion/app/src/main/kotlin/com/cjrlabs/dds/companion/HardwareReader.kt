package com.cjrlabs.dds.companion

import android.content.Context
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.net.wifi.ScanResult
import android.net.wifi.WifiManager
import android.os.Build
import android.os.StatFs
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.nio.ByteBuffer
import kotlin.random.Random

/** Hardware details the shell can't read cleanly, and the storage speed test. */
internal class HardwareReader(private val context: Context) {

    /** {"cameras":[{"id","front","w","h"}],"wifi":["11n","11ac",…]}; Wi-Fi standards only on Android 11+. */
    fun hardware(): JSONObject {
        val cameras = JSONArray()
        runCatching {
            val manager = context.getSystemService(CameraManager::class.java)
            for (id in manager.cameraIdList) {
                val c = manager.getCameraCharacteristics(id)
                val size = c.get(CameraCharacteristics.SENSOR_INFO_PIXEL_ARRAY_SIZE) ?: continue
                cameras.put(JSONObject()
                    .put("id", id)
                    .put("front", c.get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_FRONT)
                    .put("w", size.width)
                    .put("h", size.height))
            }
        }

        val result = JSONObject().put("cameras", cameras)
        if (Build.VERSION.SDK_INT >= 30) {
            runCatching {
                val wifi = context.applicationContext.getSystemService(WifiManager::class.java)
                val standards = JSONArray()
                val known = buildList {
                    add(ScanResult.WIFI_STANDARD_11N to "11n")
                    add(ScanResult.WIFI_STANDARD_11AC to "11ac")
                    add(ScanResult.WIFI_STANDARD_11AX to "11ax")
                    if (Build.VERSION.SDK_INT >= 33) add(ScanResult.WIFI_STANDARD_11BE to "11be")
                }
                for ((standard, name) in known) {
                    if (wifi.isWifiStandardSupported(standard)) standards.put(name)
                }
                result.put("wifi", standards)
            }
        }
        return result
    }

    /**
     * Writes [mb] MB of random data (compressing file systems can't cheat), syncs it and reads it back past the page
     * cache: {"write":MB/s,"read":MB/s,"mb":N} ("read" missing when direct reading isn't possible), or
     * {"error":"space"} when less than 1 GB would stay free. The file lives in the companion's cache and is always
     * deleted.
     */
    fun speedTest(mb: Int): JSONObject {
        val dir = context.cacheDir
        if (StatFs(dir.path).availableBytes < (mb + 1024L) * MB) {
            return JSONObject().put("error", "space")
        }

        val file = File(dir, "dds-speedtest.bin")
        val chunk = ByteArray(CHUNK).also { Random.nextBytes(it) }
        try {
            val writeStart = System.nanoTime()
            FileOutputStream(file).use { out ->
                repeat(mb * MB / CHUNK) { out.write(chunk) }
                out.fd.sync()
            }
            val writeNs = System.nanoTime() - writeStart
            val readNs = readDirect(file)

            val result = JSONObject().put("write", mb * 1e9 / writeNs).put("mb", mb)
            if (readNs != null) result.put("read", mb * 1e9 / readNs)
            return result
        } finally {
            file.delete()
        }
    }

    /**
     * Reads the file with O_DIRECT, past the page cache (the file was just written, a normal read would come from
     * RAM). O_DIRECT needs a block-aligned buffer, which Java only offers from Android 13 (alignedSlice). Null when
     * that isn't possible.
     */
    private fun readDirect(file: File): Long? {
        if (Build.VERSION.SDK_INT < 33) return null
        // Not in OsConstants: the kernel's value, which differs between ARM and x86.
        val direct = if (Build.SUPPORTED_ABIS.firstOrNull()?.startsWith("arm") == true) 0x10000 else 0x4000
        val buffer = ByteBuffer.allocateDirect(CHUNK + ALIGN).alignedSlice(ALIGN)
        val fd = runCatching { Os.open(file.path, OsConstants.O_RDONLY or direct, 0) }.getOrNull() ?: return null
        try {
            val start = System.nanoTime()
            while (true) {
                buffer.clear()
                if (Os.read(fd, buffer) <= 0) break
            }
            return System.nanoTime() - start
        } catch (e: ErrnoException) {
            return null // e.g. EINVAL: the file system doesn't do direct I/O
        } finally {
            Os.close(fd)
        }
    }

    private companion object {
        const val ALIGN = 4096
        const val MB = 1024 * 1024
        const val CHUNK = 4 * MB
    }
}
