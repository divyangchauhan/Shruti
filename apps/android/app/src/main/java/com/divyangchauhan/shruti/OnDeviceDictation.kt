package com.divyangchauhan.shruti

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.speech.RecognitionListener
import android.speech.RecognizerIntent
import android.speech.SpeechRecognizer
import java.util.Locale

internal class OnDeviceDictation(
    private val context: Context,
    private val onState: (Phase, Int) -> Unit,
    private val onTranscript: (String) -> Int,
) {
    enum class Phase { IDLE, STARTING, LISTENING, PROCESSING }

    private var active: SpeechRecognizer? = null
    private var phase = Phase.IDLE

    fun toggle() {
        when (phase) {
            Phase.IDLE -> start()
            Phase.LISTENING -> {
                update(Phase.PROCESSING, R.string.dictation_processing)
                active?.stopListening()
            }
            Phase.STARTING, Phase.PROCESSING -> Unit
        }
    }

    fun cancel() {
        val recognizer = active
        active = null
        phase = Phase.IDLE
        recognizer?.cancel()
        recognizer?.destroy()
    }

    private fun start() {
        if (context.checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            update(Phase.IDLE, R.string.microphone_needed)
            return
        }

        val recognizer = try {
            SpeechRecognizer.createOnDeviceSpeechRecognizer(context)
        } catch (_: UnsupportedOperationException) {
            update(Phase.IDLE, R.string.recognizer_unavailable)
            return
        } catch (_: SecurityException) {
            update(Phase.IDLE, R.string.microphone_needed)
            return
        }

        active = recognizer
        recognizer.setRecognitionListener(Listener(recognizer))
        update(Phase.STARTING, R.string.dictation_starting)

        try {
            recognizer.startListening(Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).apply {
                putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
                putExtra(RecognizerIntent.EXTRA_LANGUAGE, Locale.getDefault().toLanguageTag())
                putExtra(RecognizerIntent.EXTRA_MAX_RESULTS, 1)
            })
        } catch (_: SecurityException) {
            finish(recognizer, R.string.microphone_needed)
        }
    }

    private fun update(nextPhase: Phase, message: Int) {
        phase = nextPhase
        onState(nextPhase, message)
    }

    private fun finish(recognizer: SpeechRecognizer, message: Int) {
        if (active !== recognizer) return
        active = null
        recognizer.destroy()
        update(Phase.IDLE, message)
    }

    private inner class Listener(private val recognizer: SpeechRecognizer) : RecognitionListener {
        override fun onReadyForSpeech(params: Bundle?) {
            if (active === recognizer && phase == Phase.STARTING) {
                update(Phase.LISTENING, R.string.dictation_listening)
            }
        }

        override fun onEndOfSpeech() {
            if (active === recognizer) update(Phase.PROCESSING, R.string.dictation_processing)
        }

        override fun onResults(results: Bundle?) {
            if (active !== recognizer) return
            val text = results
                ?.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION)
                ?.firstOrNull()
                ?.trim()
            val message = if (text.isNullOrEmpty()) R.string.no_speech else onTranscript(text)
            finish(recognizer, message)
        }

        override fun onError(error: Int) {
            val message = when (error) {
                SpeechRecognizer.ERROR_INSUFFICIENT_PERMISSIONS -> R.string.microphone_needed
                SpeechRecognizer.ERROR_NO_MATCH, SpeechRecognizer.ERROR_SPEECH_TIMEOUT -> R.string.no_speech
                SpeechRecognizer.ERROR_LANGUAGE_NOT_SUPPORTED,
                SpeechRecognizer.ERROR_LANGUAGE_UNAVAILABLE -> R.string.offline_language_unavailable
                SpeechRecognizer.ERROR_RECOGNIZER_BUSY -> R.string.recognizer_busy
                else -> R.string.dictation_failed
            }
            finish(recognizer, message)
        }

        override fun onBeginningOfSpeech() = Unit
        override fun onRmsChanged(rmsdB: Float) = Unit
        override fun onBufferReceived(buffer: ByteArray?) = Unit
        override fun onPartialResults(partialResults: Bundle?) = Unit
        override fun onEvent(eventType: Int, params: Bundle?) = Unit
    }
}
