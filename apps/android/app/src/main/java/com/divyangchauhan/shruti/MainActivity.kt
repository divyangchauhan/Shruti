package com.divyangchauhan.shruti

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.provider.Settings
import android.speech.SpeechRecognizer
import android.view.View
import android.view.WindowInsets
import android.view.inputmethod.InputMethodManager
import android.widget.Button
import android.widget.EditText
import android.widget.TextView

class MainActivity : Activity() {
    private lateinit var microphoneButton: Button
    private lateinit var keyboardButton: Button
    private lateinit var dictateButton: Button
    private lateinit var status: TextView
    private lateinit var preview: EditText
    private val dictation by lazy { OnDeviceDictation(this, ::renderDictation, ::insertIntoPreview) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        findViewById<View>(R.id.content).setOnApplyWindowInsetsListener { view, insets ->
            val padding = insets.getInsets(
                WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime(),
            )
            view.setPadding(padding.left, padding.top, padding.right, padding.bottom)
            insets
        }

        microphoneButton = findViewById(R.id.microphone)
        keyboardButton = findViewById(R.id.keyboard)
        dictateButton = findViewById(R.id.dictate)
        status = findViewById(R.id.status)
        preview = findViewById(R.id.preview)

        microphoneButton.setOnClickListener { requestMicrophone() }
        keyboardButton.setOnClickListener {
            val inputMethods = getSystemService(InputMethodManager::class.java) ?: return@setOnClickListener
            if (keyboardEnabled(inputMethods)) {
                inputMethods.showInputMethodPicker()
            } else {
                startActivity(Intent(Settings.ACTION_INPUT_METHOD_SETTINGS))
            }
        }
        dictateButton.setOnClickListener {
            if (canRecord()) dictation.toggle() else requestMicrophone()
        }
    }

    override fun onResume() {
        super.onResume()
        refreshSetup()
    }

    override fun onStop() {
        dictation.cancel()
        super.onStop()
    }

    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray,
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == MICROPHONE_REQUEST) refreshSetup()
    }

    private fun canRecord(): Boolean =
        checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    private fun requestMicrophone() {
        requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), MICROPHONE_REQUEST)
    }

    private fun keyboardEnabled(inputMethods: InputMethodManager): Boolean =
        inputMethods.enabledInputMethodList.any { it.serviceName == DictationKeyboard::class.java.name }

    private fun refreshSetup() {
        val granted = canRecord()
        microphoneButton.isEnabled = !granted
        microphoneButton.setText(if (granted) R.string.microphone_allowed else R.string.allow_microphone)
        val enabled = getSystemService(InputMethodManager::class.java)?.let(::keyboardEnabled) == true
        keyboardButton.setText(if (enabled) R.string.choose_keyboard else R.string.enable_keyboard)

        val message = when {
            !SpeechRecognizer.isOnDeviceRecognitionAvailable(this) -> R.string.recognizer_unavailable
            !granted -> R.string.microphone_needed
            else -> R.string.preview_ready
        }
        renderDictation(OnDeviceDictation.Phase.IDLE, message)
    }

    private fun renderDictation(phase: OnDeviceDictation.Phase, message: Int) {
        status.setText(message)
        dictateButton.setText(
            if (phase == OnDeviceDictation.Phase.LISTENING) R.string.stop_dictation else R.string.start_dictation,
        )
        dictateButton.isEnabled = phase == OnDeviceDictation.Phase.LISTENING ||
            (phase == OnDeviceDictation.Phase.IDLE && message != R.string.recognizer_unavailable)
    }

    private fun insertIntoPreview(text: String): Int {
        val draft = preview.text
        val start = preview.selectionStart.takeIf { it >= 0 } ?: draft.length
        val end = preview.selectionEnd.takeIf { it >= 0 } ?: start
        val from = minOf(start, end)
        val to = maxOf(start, end)
        draft.replace(from, to, text)
        preview.setSelection(from + text.length)
        return R.string.dictation_inserted
    }

    private companion object {
        const val MICROPHONE_REQUEST = 1
    }
}
