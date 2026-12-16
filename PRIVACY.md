# Privacy policy

Effective date: December 16, 2026

This policy covers Shruti, the Windows dictation app developed by Divyang
Chauhan.

## Speech and transcription

Shruti processes microphone audio and converts it to text on your computer.
Dictation works locally without an account. You can separately choose to
contribute a saved sample for speech model training.

By default, Shruti keeps microphone audio in memory. If you turn on
"Save dictation audio" in Settings, Shruti saves a local WAV file for each
transcribed recording. Turning the switch off applies to future recordings.
Use "Open recordings folder" in Settings to find or delete saved audio.
Deleting a transcript leaves its audio file in that folder.
New recordings use the dictation ID to link the WAV to its history entry. To link an
older recording, open the transcript's options, choose "Link saved recording",
listen to the WAV, and confirm the match. You can unlink it under "Saved recording".

Shruti saves non-empty dictations in a local transcript history,
including the original and final text, time, recording duration, word and edit
counts, and destination process name when available. The Transcriptions page
lets you delete individual entries or clear the history. Insights summarizes
that local history; it does not upload it.

Optional transcript cleanup also runs on your computer. Both the original and
cleaned text remain available in your local history until you delete them.

## Optional speech training contributions

To save a single recording for review, select "Record a training sample" in
Transcriptions under History options. This stores that WAV and transcript
locally and leaves your everyday audio saving preference alone.

In builds with contributions enabled, choose "Contribute to speech training"
from a linked recording's transcript options. Listen to the clip, edit the
words to match your speech, and check the consent box before choosing "Send
this sample". Each submission covers one clip. Saving audio locally, linking
an older WAV, and enabling analytics do not grant permission to share it.

The developer can review your voice and the transcript and use them to train
and distribute Shruti speech models. Share only your own speech and exclude
confidential information. A Cloudflare Worker receives your connection IP
for rate limiting and stores the WAV samples, reviewed transcript, consent
version and a random receipt in a private Cloudflare R2 bucket. The submission
omits the local filename, dictation ID, app name and other history entries.

Samples have no automatic expiry. The developer keeps them for review and
training until removal. Shruti saves the random receipt and a fingerprint
of the reviewed pair with the local history entry so a retry can reuse it.
Keep your receipt and email code@divyang.dev to request deletion of the
sample and its copies in future training sets. Deleting a local transcript
does not withdraw a submission. Removing a sample cannot change a model
already trained with it.

## Keyboard, active applications, and clipboard

Shruti monitors keyboard events to recognize your configured dictation
shortcuts. It uses information about the active window and focused text field
to insert your transcript into the application you selected.

When nearby cursor text is enabled, Shruti may read up to 512 characters before
the caret, 512 selected characters, and 512 characters after it. This helps
recognize nearby names and join the dictated text with existing text. Shruti
discards this context after that dictation. It does not send or save the context.
The reader skips password fields, recognized address bars and sensitive fields,
recognized banking and payment applications, Shruti's windows, and controls
whose caret cannot be determined. You can disable this option on the Models page.

The Dictionary page has a separate "Suggest corrections after dictation" switch.
It defaults to off. When enabled, Shruti watches the field where it just inserted
text for five seconds by default. You can change the window to 1 through 120 seconds.
Shruti checks the inserted passage and a short amount of surrounding text to identify
the same passage after an edit. It stops watching when focus changes or the timer expires.
Suggestions stay in memory. Only a word pair you review and save goes into Dictionary.

Copy and paste operations place transcript text on the Windows clipboard.
Paste fallback may read and temporarily preserve existing clipboard contents
so it can restore them after insertion. Other applications, Windows clipboard
history, and clipboard synchronization may retain clipboard text according to
your settings. The destination application handles inserted text under its own
privacy practices.

## Local files and diagnostics

Shruti stores downloaded models, settings such as your microphone and shortcut
choices, local calendar markers for anonymous daily usage pings in
`Settings\analytics.json`, and transcription performance measurements on your
computer. Its default data location is `%LOCALAPPDATA%\Shruti`. Windows
packaging can redirect local application data into the app's package storage.

Your Dictionary vocabulary, explicit correction rules, snippets, and transcript
history are saved in a local SQLite database. You can remove entries on their
respective pages. Cleanup diagnostics record rule names or failures, without
recording transcript text or cursor context.

The app displays local diagnostic information to help explain failures. This
can include the target process name, window identifiers, processing device,
insertion results, and transcript length. The diagnostic summary omits
transcript text and window titles. It is not automatically sent to the
developer.

## Anonymous usage statistics

Official builds of Shruti send at most one anonymous `app_active` event per UTC
day to measure daily, weekly, and monthly active usage (DAU / WAU / MAU) across
distribution channels.

Each ping is sent over HTTPS through a Cloudflare Worker proxy at
`t.divyang.dev` to PostHog in the EU (`eu.i.posthog.com`) and contains only:

- App name (`shruti`), app version, and distribution channel (`store`, `msi`,
  `winget`, `scoop`, or `portable`)
- Coarse Windows release (`win11`, `win10`, or `windows`)
- Selected built-in speech model ID and resolved compute processor (`auto`,
  `cpu`, `gpu`, or `npu`)
- Local calendar rollover flags (`daily`, `weekly`, `monthly`, `first_seen`, and
  whole days since the previous active day)
- A fresh random UUID generated only for that single request

Shruti never sends microphone audio, transcripts, window titles, target app
names, file paths, or a persistent device or user ID. It disables PostHog
person profiles (`$process_person_profile: false`) and GeoIP lookup
(`$geoip_disable: true`), strips client IP headers at the proxy, and enables IP
discarding in PostHog. Failed requests when offline are dropped without storing
a backlog.

You can disable daily usage statistics at any time in **Settings -> Dictation**
by turning off **Anonymous usage statistics**, or by setting
`"analyticsEnabled": false` in `%LOCALAPPDATA%\Shruti\Settings\settings.json`.
Source builds compiled without `SHRUTI_POSTHOG_TOKEN` /
`SHRUTI_POSTHOG_PROJECT_TOKEN` never send analytics pings regardless of this
setting.

## Optional dictation outcome analytics

"Share dictation outcomes" in Settings under Dictation is off by default,
including after an upgrade. If you turn it on, Shruti sends one event per
dictation through `t.divyang.dev` to PostHog in the EU to help the developer
measure failures by app version. The event contains the app name (`shruti`),
app version, the outcome, and a new random ID for that report. Outcomes include
insertion, preview by choice or fallback, copy only, no speech, cancellation,
and failure.

Analytics reports contain no recordings, transcripts, corrections, window or
process names, error messages, or persistent device IDs. The proxy strips
client IP headers, the PostHog project discards IP data with location
enrichment disabled, and Shruti requests no person profile. Turning the switch
off stops future reports and cancels pending requests. Events already received
by PostHog remain there. Shruti drops failed reports without storing them for
later.

## Model downloads and other services

Downloading a model makes an HTTPS request to Hugging Face and may follow
redirects to its download infrastructure. Those services receive your IP
address and request information, including which model files you request.
Model downloads do not include your microphone audio or transcripts.
See the [Hugging Face privacy policy](https://huggingface.co/privacy).

Once a model is installed, local dictation does not require an internet
connection. You can also import a compatible model from your computer.

Microsoft handles Store installation, updates, and any Store or Windows
diagnostic collection under its own settings and
[privacy statement](https://privacy.microsoft.com/privacystatement).

## Your choices and deletion

You can stop dictation, exit Shruti, or revoke microphone access through
Windows privacy settings. You can remove downloaded models in the app.
You can disable cleanup or nearby cursor text on the Models page. Dictionary changes
require an explicit save action. Reviewing a suggested spelling correction does
not save it until you confirm the rule.

To remove remaining local data, exit Shruti and delete its data folder. This
removes saved preferences, vocabulary, snippets, history, and models. Preferences
and models must be configured or downloaded again. Uninstalling the app may leave data outside its package storage, so
check `%LOCALAPPDATA%\Shruti` as well. Delete any copies you saved elsewhere
separately. Removing Shruti's files does not remove text already inserted into
other apps or retained in clipboard history or backups.

## Support and contact

For privacy questions, contact Divyang Chauhan at
[code@divyang.dev](mailto:code@divyang.dev). If you email diagnostic details,
screenshots, audio, or transcripts, the developer receives the information you
choose to include and uses it to respond to your request.

You can also report issues at
[Shruti's GitHub issue tracker](https://github.com/divyangchauhan/Shruti/issues).
GitHub issues are public. Do not post private dictation, recordings, or other
sensitive information there. GitHub handles information submitted to its
service under its [privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## Changes to this policy

Updates will appear on this page with a revised effective date.
