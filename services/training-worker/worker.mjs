const maxSamplesBytes = 16000 * 2 * 60;
const maxWavBase64 = 4 * Math.ceil((44 + maxSamplesBytes) / 3);
// .NET JSON may escape each UTF-16 code unit in the reviewed transcript.
const maxRequestBytes = maxWavBase64 + 8000 * 6 + 256;
const route = /^\/v1\/contributions\/([a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12})$/;

function validWav(encoded) {
  if (typeof encoded !== "string" || encoded.length > maxWavBase64) return false;
  const bytes = atob(encoded);
  if (bytes.length <= 44 || bytes.length > 44 + maxSamplesBytes || bytes.length % 2 ||
      bytes.slice(0, 4) !== "RIFF" || bytes.slice(8, 16) !== "WAVEfmt " ||
      bytes.slice(36, 40) !== "data" || encoded.length !== 4 * Math.ceil(bytes.length / 3)) return false;
  const header = new DataView(Uint8Array.from(bytes.slice(0, 44), c => c.charCodeAt(0)).buffer);
  return header.getUint32(4, true) === bytes.length - 8 && header.getUint32(16, true) === 16 &&
    header.getUint16(20, true) === 1 && header.getUint16(22, true) === 1 &&
    header.getUint32(24, true) === 16000 && header.getUint32(28, true) === 32000 &&
    header.getUint16(32, true) === 2 && header.getUint16(34, true) === 16 &&
    header.getUint32(40, true) === bytes.length - 44;
}

export default {
  async fetch(request, env) {
    const match = route.exec(new URL(request.url).pathname);
    if (!match) return new Response(null, { status: 404 });
    if (request.method !== "PUT") return new Response(null, { status: 405, headers: { Allow: "PUT" } });
    if (request.headers.get("Content-Type")?.split(";")[0] !== "application/json")
      return new Response(null, { status: 415 });
    // Cloudflare sets Content-Length for fixed-size requests. Refuse chunked and encoded bodies.
    const length = request.headers.get("Content-Length");
    if (!length || !/^\d+$/.test(length)) return new Response(null, { status: 411 });
    if (+length > maxRequestBytes || request.headers.has("Content-Encoding"))
      return new Response(null, { status: 413 });
    const limit = await env.INTAKE_LIMIT.limit({ key: request.headers.get("CF-Connecting-IP") || "local" });
    if (!limit.success) return new Response(null, { status: 429, headers: { "Retry-After": "60" } });

    let sample;
    try {
      sample = await request.json();
      if (sample.consentVersion !== 1 || typeof sample.transcript !== "string" ||
          !sample.transcript.trim() || sample.transcript.length > 8000 || !validWav(sample.wav))
        return new Response(null, { status: 422 });
    } catch {
      return new Response(null, { status: 400 });
    }

    const id = match[1];
    const key = `incoming/${id}.json`;
    // Store both parts together. Ignore client metadata such as filenames or history IDs.
    const body = JSON.stringify({ consentVersion: 1, transcript: sample.transcript, wav: sample.wav });
    const sha256 = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(body));
    const result = await env.CONTRIBUTIONS.put(key, body, {
      onlyIf: { etagDoesNotMatch: "*" }, sha256, httpMetadata: { contentType: "application/json" }
    });
    if (result) return new Response(id, { status: 201 });
    const prior = await env.CONTRIBUTIONS.head(key);
    const digest = new Uint8Array(sha256);
    const stored = new Uint8Array(prior?.checksums.sha256);
    if (stored.length === digest.length && digest.every((value, index) => value === stored[index]))
      return new Response(id);
    return new Response(null, { status: 409 });
  }
};
