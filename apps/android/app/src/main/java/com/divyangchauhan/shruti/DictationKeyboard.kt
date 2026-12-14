package com.divyangchauhan.shruti

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.inputmethodservice.InputMethodService
import android.speech.SpeechRecognizer
import android.text.InputType
import android.view.View
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputMethodManager
import android.widget.Button
import android.widget.FrameLayout
import android.widget.TextView

class DictationKeyboard : InputMethodService() {
    private var status: TextView? = null
    private var dictateButton: Button? = null
    private var target: InputConnection? = null
    private var acceptsDictation = false
    private val dictation by lazy { OnDeviceDictation(this, ::renderDictation, ::commitTranscript) }

    override fun onCreateInputView(): View {
        val view = FrameLayout(this).apply { setBackgroundColor(getColor(R.color.panel)) }
        layoutInflater.inflate(R.layout.keyboard, view, true)
        status = view.findViewById(R.id.keyboard_status)
        dictateButton = view.findViewById<Button>(R.id.keyboard_dictate).apply {
            setOnClickListener { onDictateButtonPressed() }
        }
        view.findViewById<Button>(R.id.switch_keyboard).setOnClickListener {
            cancelDictation()
            showReadyState()
            getSystemService(InputMethodManager::class.java)?.showInputMethodPicker()
        }
        showReadyState()
        return view
    }

    override fun onStartInput(attribute: EditorInfo?, restarting: Boolean) {
        super.onStartInput(attribute, restarting)
        cancelDictation()
        acceptsDictation = attribute != null && permitsDictation(attribute.inputType)
        showReadyState()
    }

    override fun onStartInputView(info: EditorInfo?, restarting: Boolean) {
        super.onStartInputView(info, restarting)
        cancelDictation()
        showReadyState()
    }

    override fun onFinishInputView(finishingInput: Boolean) {
        cancelDictation()
        super.onFinishInputView(finishingInput)
    }

    override fun onFinishInput() {
        cancelDictation()
        acceptsDictation = false
        super.onFinishInput()
    }

    override fun onDestroy() {
        cancelDictation()
        super.onDestroy()
    }

    private fun onDictateButtonPressed() {
        if (!acceptsDictation) return
        if (!canRecord()) {
            startActivity(Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            return
        }
        if (target == null) target = currentInputConnection ?: return
        dictation.toggle()
    }

    private fun canRecord(): Boolean =
        checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    private fun cancelDictation() {
        target = null
        dictation.cancel()
    }

    private fun showReadyState() {
        val message = when {
            !acceptsDictation -> R.string.use_another_keyboard
            !SpeechRecognizer.isOnDeviceRecognitionAvailable(this) -> R.string.recognizer_unavailable
            !canRecord() -> R.string.keyboard_permission_needed
            else -> R.string.keyboard_ready
        }
        renderDictation(OnDeviceDictation.Phase.IDLE, message)
    }

    private fun renderDictation(phase: OnDeviceDictation.Phase, message: Int) {
        if (phase == OnDeviceDictation.Phase.IDLE) target = null
        status?.setText(message)
        dictateButton?.setText(when {
            phase == OnDeviceDictation.Phase.LISTENING -> R.string.stop_dictation
            message == R.string.keyboard_permission_needed -> R.string.open_shruti
            else -> R.string.start_dictation
        })
        dictateButton?.isEnabled = acceptsDictation &&
            (phase == OnDeviceDictation.Phase.LISTENING ||
                (phase == OnDeviceDictation.Phase.IDLE && message != R.string.recognizer_unavailable))
    }

    private fun commitTranscript(text: String): Int {
        val connection = target
        if (!acceptsDictation || connection == null || connection !== currentInputConnection) {
            return R.string.dictation_target_changed
        }
        return if (connection.commitText(text, 1)) R.string.dictation_inserted else R.string.dictation_target_changed
    }

    private fun permitsDictation(inputType: Int): Boolean {
        if (inputType and InputType.TYPE_MASK_CLASS != InputType.TYPE_CLASS_TEXT) return false
        return when (inputType and InputType.TYPE_MASK_VARIATION) {
            InputType.TYPE_TEXT_VARIATION_PASSWORD,
            InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD,
            InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD -> false
            else -> true
        }
    }
}
