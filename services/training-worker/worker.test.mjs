import assert from "node:assert/strict";
import { test } from "node:test";
import worker from "./worker.mjs";

const id = "926dcd88-7913-40ef-a4b4-94f237d08168";
const url = `https://local.test/v1/contributions/${id}`;
function sample() {
  // Two 16-bit samples in a canonical 44-byte WAV header.
  const wav = Buffer.from("524946462800000057415645666d74201000000001000100803e0000007d000002001000646174610400000000001000", "hex");
  return { consentVersion: 1, transcript: "Reviewed words", wav: wav.toString("base64") };
}

function put(data, headers = {}) {
  const body = JSON.stringify(data);
  return new Request(url, { method: "PUT", body, headers: {
    "Content-Type": "application/json", "Content-Length": String(Buffer.byteLength(body)), ...headers
  } });
}

function bindings() {
  const objects = new Map();
  return {
    objects, INTAKE_LIMIT: { limit: async () => ({ success: true }) },
    CONTRIBUTIONS: {
      async put(key, body, options) {
        assert.equal(options.onlyIf.etagDoesNotMatch, "*");
        if (objects.has(key)) return null;
        const object = { body, checksums: { sha256: options.sha256 } };
        objects.set(key, object);
        return object;
      },
      head: async key => objects.get(key)
    }
  };
}

test("stores one reviewed pair and handles identical and conflicting retries", async () => {
  const env = bindings();
  const data = sample();
  const accepted = await worker.fetch(put({ ...data, fileName: "private.wav" }), env);
  assert.equal(accepted.status, 201);
  assert.equal(await accepted.text(), id);
  assert.equal((await worker.fetch(put(data), env)).status, 200);
  assert.equal((await worker.fetch(put({ ...data, transcript: "Other words" }), env)).status, 409);
  assert.deepEqual(JSON.parse(env.objects.get(`incoming/${id}.json`).body), data);
  assert.equal(env.objects.size, 1);
});

test("rejects missing consent, invalid audio, oversize and read requests before storage", async () => {
  const env = bindings();
  for (const invalid of [{ consentVersion: 0 }, { transcript: " " }, { wav: "AA==" },
    { wav: sample().wav + "AAAA" }, { transcript: "x".repeat(8001) }]) {
    assert.equal((await worker.fetch(put({ ...sample(), ...invalid }), env)).status, 422);
  }
  assert.equal((await worker.fetch(put(sample(), { "Content-Length": "3000000" }), env)).status, 413);
  assert.equal((await worker.fetch(new Request(url), env)).status, 405);
  env.INTAKE_LIMIT.limit = async () => ({ success: false });
  assert.equal((await worker.fetch(put(sample()), env)).status, 429);
  assert.equal(env.objects.size, 0);
});
