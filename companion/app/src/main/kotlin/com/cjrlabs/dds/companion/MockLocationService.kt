package com.cjrlabs.dds.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Intent
import android.location.Location
import android.location.LocationManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.SystemClock
import org.json.JSONObject

/**
 * Virtual location: the PC starts this service with a position, it reports that position as GPS, network and fused
 * location until the PC stops it. Started only by the PC (DUMP = adb shell):
 *
 * `am start-foreground-service -n com.cjrlabs.dds.companion/.MockLocationService --es lat 52.52 --es lon 13.405`
 * `am start-service -n com.cjrlabs.dds.companion/.MockLocationService -a com.cjrlabs.dds.companion.STOP_LOCATION`
 *
 * Android only accepts test providers from the app chosen as "mock location app"; the PC sets that with
 * `appops set com.cjrlabs.dds.companion android:mock_location allow`. The notification stays while it runs, so the
 * user always sees that the location is not real.
 */
class MockLocationService : Service() {

    private val handler = Handler(Looper.getMainLooper())
    private var providers = emptyList<String>()

    private val tick = object : Runnable {
        override fun run() {
            push()
            handler.postDelayed(this, INTERVAL_MS)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }

        // Strings, not floats: "am --ef" would be fine too, but strings keep the PC's formatting in one place.
        val lat = intent?.getStringExtra("lat")?.toDoubleOrNull()
        val lon = intent?.getStringExtra("lon")?.toDoubleOrNull()
        startForeground(NOTIFICATION_ID, notification(lat, lon))
        if (lat == null || lon == null || lat !in -90.0..90.0 || lon !in -180.0..180.0) {
            state = JSONObject().put("active", false).put("error", "invalid")
            stopSelf()
            return START_NOT_STICKY
        }

        try {
            if (providers.isEmpty()) {
                providers = addProviders()
            }
        } catch (e: SecurityException) {
            // Not the mock location app (the PC's appops call failed or was undone in the developer options).
            state = JSONObject().put("active", false).put("error", "not_allowed").put("detail", e.message.orEmpty())
            stopSelf()
            return START_NOT_STICKY
        }

        position = lat to lon
        state = JSONObject().put("active", true).put("lat", lat).put("lon", lon)
        handler.removeCallbacks(tick)
        tick.run()
        // Killed for memory: don't come back on its own with a stale position, the PC starts it again.
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        handler.removeCallbacks(tick)
        val manager = getSystemService(LocationManager::class.java)
        for (provider in providers) {
            try {
                manager.removeTestProvider(provider)
            } catch (_: Exception) {
                // Already gone (the user switched the mock app off): nothing to undo.
            }
        }

        providers = emptyList()
        position = null
        if (state.optBoolean("active")) {
            state = JSONObject().put("active", false)
        }

        super.onDestroy()
    }

    private fun addProviders(): List<String> {
        val manager = getSystemService(LocationManager::class.java)
        val names = buildList {
            add(LocationManager.GPS_PROVIDER)
            add(LocationManager.NETWORK_PROVIDER)
            // Most apps ask Android's fused provider (Android 12+) or Google's, which builds on gps and network.
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) add(LocationManager.FUSED_PROVIDER)
        }

        val added = mutableListOf<String>()
        for (name in names) {
            try {
                manager.removeTestProvider(name)
            } catch (_: Exception) {
                // Wasn't there.
            }

            try {
                addTestProvider(manager, name)
            } catch (e: IllegalArgumentException) {
                // A provider this device doesn't know (fused on some vendors): skip it.
                continue
            }

            manager.setTestProviderEnabled(name, true)
            added += name
        }

        return added
    }

    // The overload with ProviderProperties (Android 12+) takes the same values; this one works on every version.
    @Suppress("DEPRECATION")
    private fun addTestProvider(manager: LocationManager, name: String) =
        manager.addTestProvider(name, false, false, false, false, true, true, true, POWER_LOW, ACCURACY_FINE)

    /** Android drops a test location that gets old; sending it every second keeps it current. */
    private fun push() {
        val (lat, lon) = position ?: return
        val manager = getSystemService(LocationManager::class.java)
        for (provider in providers) {
            val location = Location(provider).apply {
                latitude = lat
                longitude = lon
                altitude = 0.0
                accuracy = ACCURACY_METERS
                time = System.currentTimeMillis()
                elapsedRealtimeNanos = SystemClock.elapsedRealtimeNanos()
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                    verticalAccuracyMeters = ACCURACY_METERS
                    bearingAccuracyDegrees = 0f
                    speedAccuracyMetersPerSecond = 0f
                }
            }

            try {
                manager.setTestProviderLocation(provider, location)
            } catch (_: Exception) {
                // Mock app switched off on the phone: end, the notification goes away and the PC sees it.
                state = JSONObject().put("active", false).put("error", "not_allowed")
                stopSelf()
                return
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun notification(lat: Double?, lon: Double?): Notification {
        val text = if (lat != null && lon != null) getString(R.string.location_text, lat, lon) else ""
        val builder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val manager = getSystemService(NotificationManager::class.java)
            manager.createNotificationChannel(
                NotificationChannel(CHANNEL, getString(R.string.location_channel), NotificationManager.IMPORTANCE_LOW),
            )
            Notification.Builder(this, CHANNEL)
        } else {
            Notification.Builder(this)
        }

        return builder
            .setSmallIcon(android.R.drawable.ic_menu_mylocation)
            .setContentTitle(getString(R.string.location_title))
            .setContentText(text)
            .setOngoing(true)
            .build()
    }

    companion object {
        const val ACTION_STOP = "com.cjrlabs.dds.companion.STOP_LOCATION"
        private const val CHANNEL = "location"
        private const val NOTIFICATION_ID = 1
        private const val INTERVAL_MS = 1000L
        private const val ACCURACY_METERS = 5f
        private const val POWER_LOW = 1 // ProviderProperties.POWER_USAGE_LOW
        private const val ACCURACY_FINE = 1 // ProviderProperties.ACCURACY_FINE

        @Volatile
        private var position: Pair<Double, Double>? = null

        /** What `location` in [CompanionProvider] reports: {"active":true,"lat":…,"lon":…} or {"active":false,"error":…}. */
        @Volatile
        var state: JSONObject = JSONObject().put("active", false)
            private set
    }
}
