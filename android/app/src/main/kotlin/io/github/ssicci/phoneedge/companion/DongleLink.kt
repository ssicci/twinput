package io.github.ssicci.phoneedge.companion

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.BluetoothStatusCodes
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import java.util.UUID

/** What the app knows about the dongle, for the screen and the notification. */
sealed class DongleState {
    /** "Nearby devices" (BLUETOOTH_CONNECT) not granted. */
    object PermissionMissing : DongleState()
    object BluetoothOff : DongleState()

    /** No bonded device looks like a Twinput dongle: the phone has not been paired yet. */
    object NotPaired : DongleState()

    /** Paired, waiting for the dongle to connect (PC off, dongle unplugged, or out of range). */
    object Searching : DongleState()

    /** Connected, but the dongle has no companion service (firmware before 0.4.0, or a stale cache). */
    data class NoService(val name: String) : DongleState()
    data class Connected(val name: String, val info: String?) : DongleState()
}

/**
 * GATT client for the Twinput dongle's companion service. The phone is already bonded and
 * connected to the dongle as a keyboard/mouse; this opens a client on the same link, writes the
 * phone model and the screen value after every connect, and the screen value again on each change.
 * Every bonded device that looks like a dongle gets an auto-connect client, so whichever dongle
 * the phone is connected to right now is used.
 */
@SuppressLint("MissingPermission") // Every entry point checks BLUETOOTH_CONNECT first.
class DongleLink(
    private val context: Context,
    private val onState: (DongleState) -> Unit,
) {
    private val handler = Handler(Looper.getMainLooper())
    private val manager = context.getSystemService(BluetoothManager::class.java)
    private val conns = mutableMapOf<String, Conn>()
    private var screen: ByteArray? = null
    private var started = false

    var state: DongleState = DongleState.Searching
        private set

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(c: Context, intent: Intent) {
            Log.i(TAG, "bt event ${intent.action?.substringAfterLast('.')}")
            refresh()
        }
    }

    fun start() {
        if (started) return
        started = true
        val filter = IntentFilter().apply {
            addAction(BluetoothAdapter.ACTION_STATE_CHANGED)
            addAction(BluetoothDevice.ACTION_BOND_STATE_CHANGED)
            addAction(BluetoothDevice.ACTION_ACL_CONNECTED)
        }
        Compat.registerSystemReceiver(context, receiver, filter)
        refresh()
    }

    fun stop() {
        if (!started) return
        started = false
        context.unregisterReceiver(receiver)
        closeAll()
        handler.removeCallbacksAndMessages(null)
    }

    /** The latest screen value; written now if a dongle is ready, and after every reconnect. */
    fun setScreen(value: ByteArray) {
        screen = value
        conns.values.filter { it.ready }.forEach { it.enqueue(Op.SCREEN) }
    }

    /** Re-reads permission, adapter state and the bonded devices, and opens or closes clients. */
    fun refresh() {
        if (!started) return
        val adapter = manager?.adapter
        when {
            context.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED -> {
                closeAll()
                publish(DongleState.PermissionMissing)
                return
            }
            adapter == null || !adapter.isEnabled -> {
                closeAll()
                publish(DongleState.BluetoothOff)
                return
            }
        }
        val candidates = try {
            adapter!!.bondedDevices.filter { d ->
                d.type != BluetoothDevice.DEVICE_TYPE_CLASSIC &&
                    CompanionProtocol.looksLikeDongle(d.name, d.uuids?.map { it.uuid })
            }
        } catch (e: SecurityException) {
            emptyList()
        }
        val wanted = candidates.associateBy { it.address }
        conns.keys.filter { it !in wanted }.forEach { conns.remove(it)?.close() }
        wanted.forEach { (address, device) -> if (address !in conns) conns[address] = Conn(device).also { it.open() } }
        updateState()
    }

    private fun closeAll() {
        conns.values.forEach { it.close() }
        conns.clear()
    }

    private fun updateState() {
        val ready = conns.values.firstOrNull { it.ready }
        val noService = conns.values.firstOrNull { it.connected && it.servicesKnown && !it.ready }
        publish(
            when {
                ready != null -> DongleState.Connected(ready.label, ready.info)
                noService != null -> DongleState.NoService(noService.label)
                conns.isEmpty() -> DongleState.NotPaired
                else -> DongleState.Searching
            },
        )
    }

    private fun publish(s: DongleState) {
        if (s == state) return
        state = s
        onState(s)
    }

    private enum class Op(val uuid: UUID) { INFO(CompanionProtocol.INFO), MODEL(CompanionProtocol.MODEL), SCREEN(CompanionProtocol.SCREEN) }

    private inner class Conn(val device: BluetoothDevice) {
        var gatt: BluetoothGatt? = null
        var connected = false
        var servicesKnown = false
        var ready = false
        var info: String? = null
        val label: String = (try { device.alias ?: device.name } catch (_: SecurityException) { null }) ?: CompanionProtocol.DONGLE_NAME
        private val ops = ArrayDeque<Op>()
        private var busy: Op? = null
        private var sentScreen: ByteArray? = null
        private var closed = false
        private val timeout = Runnable {
            Log.w(TAG, "${device.address}: ${busy?.name} timed out, reconnecting")
            reopen()
        }

        // Android 17 adds connectGatt(BluetoothGattConnectionSettings, ...); this form works on every supported version.
        @Suppress("DEPRECATION")
        fun open() {
            closed = false
            // autoConnect: connect whenever the dongle's link is up (now, or later), without a time limit.
            gatt = device.connectGatt(context, true, callback, BluetoothDevice.TRANSPORT_LE)
            Log.i(TAG, "${device.address}: waiting for the dongle")
        }

        fun close() {
            closed = true
            handler.removeCallbacks(timeout)
            gatt?.close()
            gatt = null
            resetLink()
        }

        private fun resetLink() {
            connected = false
            servicesKnown = false
            ready = false
            ops.clear()
            busy = null
            sentScreen = null
        }

        /** Closes and opens a fresh client after a short pause (also clears GATT error 133 states). */
        fun reopen() {
            handler.removeCallbacks(timeout)
            gatt?.close()
            gatt = null
            resetLink()
            updateState()
            handler.postDelayed({ if (!closed && started) open() }, REOPEN_DELAY_MS)
        }

        fun enqueue(op: Op) {
            if (op in ops) return
            ops.addLast(op)
            pump()
        }

        private fun pump() {
            val g = gatt ?: return
            if (busy != null || !ready) return
            while (ops.isNotEmpty()) {
                val op = ops.removeFirst()
                val ch = g.getService(CompanionProtocol.SERVICE)?.getCharacteristic(op.uuid) ?: continue
                val issued = when (op) {
                    Op.INFO -> g.readCharacteristic(ch)
                    Op.MODEL -> write(g, ch, CompanionProtocol.encodeModel(Build.MODEL))
                    Op.SCREEN -> {
                        val value = screen
                        if (value == null || value.contentEquals(sentScreen)) continue
                        write(g, ch, value).also { if (it) sentScreen = value }
                    }
                }
                if (issued) {
                    busy = op
                    handler.postDelayed(timeout, OP_TIMEOUT_MS)
                    return
                }
                Log.w(TAG, "${device.address}: could not start ${op.name}")
            }
        }

        @Suppress("DEPRECATION")
        private fun write(g: BluetoothGatt, ch: BluetoothGattCharacteristic, value: ByteArray): Boolean {
            val type = BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT
            return if (Build.VERSION.SDK_INT >= 33) {
                g.writeCharacteristic(ch, value, type) == BluetoothStatusCodes.SUCCESS
            } else {
                ch.writeType = type
                ch.value = value
                g.writeCharacteristic(ch)
            }
        }

        private fun finish(op: Op, status: Int, value: ByteArray?) {
            if (busy != op) return
            handler.removeCallbacks(timeout)
            busy = null
            if (status != BluetoothGatt.GATT_SUCCESS) {
                Log.w(TAG, "${device.address}: ${op.name} failed, status $status")
                if (op == Op.SCREEN) sentScreen = null
            } else when (op) {
                Op.INFO -> {
                    info = value?.toString(Charsets.US_ASCII)?.trim()
                    updateState()
                }
                Op.MODEL -> Prefs.log(context, context.getString(R.string.log_model_sent, Build.MODEL))
                Op.SCREEN -> Log.i(TAG, "${device.address}: screen sent ${screen?.joinToString(" ") { "%02X".format(it) }}")
            }
            pump()
        }

        val callback = object : BluetoothGattCallback() {
            override fun onConnectionStateChange(g: BluetoothGatt, status: Int, newState: Int) {
                handler.post {
                    if (g != gatt) return@post
                    Log.i(TAG, "${device.address}: state=$newState status=$status")
                    if (newState == BluetoothProfile.STATE_CONNECTED && status == BluetoothGatt.GATT_SUCCESS) {
                        connected = true
                        g.discoverServices()
                    } else if (newState == BluetoothProfile.STATE_DISCONNECTED) {
                        if (ready) Prefs.log(context, context.getString(R.string.log_dongle_disconnected, label))
                        reopen()
                    }
                }
            }

            override fun onServicesDiscovered(g: BluetoothGatt, status: Int) {
                handler.post {
                    if (g != gatt) return@post
                    servicesKnown = true
                    val found = status == BluetoothGatt.GATT_SUCCESS && g.getService(CompanionProtocol.SERVICE) != null
                    if (found && !ready) {
                        ready = true
                        Prefs.log(context, context.getString(R.string.log_dongle_connected, label))
                        ops.clear()
                        sentScreen = null
                        ops.addAll(listOf(Op.INFO, Op.MODEL, Op.SCREEN))
                        pump()
                    } else if (!found) {
                        ready = false
                        Log.w(TAG, "${device.address}: companion service not found (status $status)")
                    }
                    updateState()
                }
            }

            // The dongle sends Service Changed once per firmware update (firmware 0.4.1+).
            override fun onServiceChanged(g: BluetoothGatt) {
                handler.post {
                    if (g != gatt) return@post
                    ready = false
                    g.discoverServices()
                }
            }

            override fun onCharacteristicWrite(g: BluetoothGatt, ch: BluetoothGattCharacteristic, status: Int) {
                val op = Op.entries.firstOrNull { it.uuid == ch.uuid } ?: return
                handler.post { if (g == gatt) finish(op, status, null) }
            }

            override fun onCharacteristicRead(g: BluetoothGatt, ch: BluetoothGattCharacteristic, value: ByteArray, status: Int) {
                handler.post { if (g == gatt && ch.uuid == CompanionProtocol.INFO) finish(Op.INFO, status, value) }
            }

            @Deprecated("Used before Android 13")
            @Suppress("DEPRECATION")
            override fun onCharacteristicRead(g: BluetoothGatt, ch: BluetoothGattCharacteristic, status: Int) {
                if (Build.VERSION.SDK_INT >= 33) return
                val value = ch.value
                handler.post { if (g == gatt && ch.uuid == CompanionProtocol.INFO) finish(Op.INFO, status, value) }
            }
        }
    }

    private companion object {
        const val TAG = "TwinputCompanion"
        const val OP_TIMEOUT_MS = 5_000L
        const val REOPEN_DELAY_MS = 2_000L
    }
}
