# Training contributions

A contributor opens **Transcriptions**, chooses **Transcript options** on an entry with a saved WAV, then **Contribute to speech training**. For older entries, use **Link saved recording** first. Turn on **Save dictation audio** in Settings to keep audio for new entries. Each submission requires separate consent.

To record just one sample while everyday audio saving is off, choose **History options → Record a training sample**. Stop dictation, then review the saved pair from the new entry's options.

## Deploy

From this directory, use Wrangler 4.36 or later with a Cloudflare account that has R2 enabled. The commands below create a Standard bucket and publish the Worker.

```sh
npx wrangler@4 login
npx wrangler@4 r2 bucket create shruti-training-private
npx wrangler@4 deploy
```

Keep the bucket private. Leave public development URLs and public bucket domains disabled. Use the Worker's HTTPS origin as the `ShrutiTrainingEndpoint` environment variable when building or packaging the desktop app. Windows CI reads the repository variable `SHRUTI_TRAINING_ENDPOINT`. An empty value hides the contribution action. The app needs only this public URL. The Worker uses an R2 binding. Confirm the Store disclosure covers voluntary voice and transcript collection before releasing a configured Store build.

## Verify locally

```sh
node --test worker.test.mjs
npx wrangler@4 dev --local --ip 127.0.0.1 --port 8787
```

Build the Debug app with `-p:ShrutiTrainingEndpoint=http://127.0.0.1:8787`. Use a disposable recording, review the transcript, send the sample, and copy its receipt. Read the stored pair with the command below. Replace RECEIPT with the value from Shruti. For production administration use `--remote` in place of `--local`.

```sh
npx wrangler@4 r2 object get shruti-training-private/incoming/RECEIPT.json --local --file sample.json
```

Each object holds the reviewed transcript, a base64-encoded mono 16 kHz PCM WAV, and consent version 1. R2 records the upload time. The service accepts up to 60 seconds and 8,000 UTF-16 code units per sample. It limits requests per connection IP per Cloudflare location. It exposes only PUT. Retries with the same receipt and content return the original receipt. A conflicting submission cannot replace the first.

## Use and deletion

Review the audio against its transcript before admitting a sample to training. Retain the receipt as the sample ID in any derived dataset. To honor a deletion request, remove that ID from pending sets and source copies and delete the intake object. An already trained or distributed model cannot be changed by deleting the source.

```sh
npx wrangler@4 r2 object delete shruti-training-private/incoming/RECEIPT.json --remote
```
