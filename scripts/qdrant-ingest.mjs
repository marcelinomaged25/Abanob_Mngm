#!/usr/bin/env node
// One-time copy of knowledge_chunks (content + Gemini embeddings) from Postgres into Qdrant.
//
//   OLD_DATABASE_URL=postgres://... QDRANT_URL=https://xxxx.cloud.qdrant.io:6333 QDRANT_API_KEY=... \
//     node scripts/qdrant-ingest.mjs
//
// Needs node 18+ and psql on PATH. Nothing is printed except counts and progress; the connection string and API key
// are never echoed. Point ids are the chunk ids, so re-running overwrites the same points instead of duplicating them.
//
// Optional: QDRANT_COLLECTION (default knowledge_chunks), QDRANT_BATCH (default 128), QDRANT_LIMIT (0 = every chunk).

import { spawn } from 'node:child_process';
import readline from 'node:readline';
import process from 'node:process';

const databaseUrl = (process.env.OLD_DATABASE_URL ?? process.env.DATABASE_URL ?? '').trim();
const qdrantUrl = (process.env.QDRANT_URL ?? '').trim().replace(/\/+$/, '');
const apiKey = (process.env.QDRANT_API_KEY ?? '').trim();
const collection = (process.env.QDRANT_COLLECTION ?? 'knowledge_chunks').trim() || 'knowledge_chunks';
const batchSize = Number(process.env.QDRANT_BATCH ?? 128);
const rowLimit = Number(process.env.QDRANT_LIMIT ?? 0);

if (!databaseUrl) fail('Set OLD_DATABASE_URL (the Postgres connection string that holds knowledge_chunks).');
if (!qdrantUrl || !apiKey) fail('Set QDRANT_URL and QDRANT_API_KEY.');
if (!Number.isInteger(batchSize) || batchSize < 1 || batchSize > 512) fail('QDRANT_BATCH must be between 1 and 512.');

function fail(message) {
  console.error(message);
  process.exit(2);
}

// libpq reads the connection from the environment, so the password never appears in psql's command line.
// Parsed by hand because a socket URL (postgresql://user@/db?host=/var/run/postgresql) is not a valid WHATWG URL.
function postgresEnvironment() {
  const match = /^postgres(?:ql)?:\/\/(?:([^:@/]*)(?::([^@/]*))?@)?([^/?]*)(?:\/([^?]*))?(?:\?(.*))?$/i.exec(databaseUrl);
  if (!match) fail('OLD_DATABASE_URL must be a postgres:// URL.');
  const [, user = '', password = '', hostPart = '', path = '', search = ''] = match;
  const params = new URLSearchParams(search);
  let host = hostPart;
  let port = params.get('port') ?? '';
  const withPort = /^(.*):(\d+)$/.exec(hostPart);
  if (withPort) { host = withPort[1]; port = withPort[2]; }
  if (params.get('host')) host = params.get('host');
  const environment = {
    ...process.env,
    PGHOST: host || 'localhost',
    PGPORT: port || '5432',
    PGUSER: decodeURIComponent(user),
    PGPASSWORD: decodeURIComponent(password),
    PGDATABASE: decodeURIComponent(path) || 'postgres'
  };
  const sslmode = params.get('sslmode');
  if (sslmode) environment.PGSSLMODE = sslmode;
  return environment;
}

// Runs one query and hands every row (already JSON, one per line) to onLine. Awaiting onLine pauses psql, so a slow
// upload never piles rows up in memory.
async function runQuery(sql, onLine) {
  const child = spawn('psql', ['-X', '-q', '-A', '-t', '-v', 'ON_ERROR_STOP=1', '-c', sql], {
    env: postgresEnvironment(),
    stdio: ['ignore', 'pipe', 'inherit']
  });
  const exited = new Promise((resolve, reject) => {
    child.on('error', reject);
    child.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`psql exited with ${code}`))));
  });
  const lines = readline.createInterface({ input: child.stdout, crlfDelay: Infinity });
  for await (const line of lines) if (line.length) await onLine(line);
  await exited;
}

async function qdrant(method, path, body) {
  const response = await fetch(`${qdrantUrl}${path}`, {
    method,
    headers: { 'content-type': 'application/json', 'api-key': apiKey },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  const text = await response.text();
  let payload = null;
  try { payload = text ? JSON.parse(text) : null; } catch { /* a proxy error page is not JSON */ }
  return { ok: response.ok, status: response.status, payload, text };
}

async function retrying(label, action) {
  let lastError;
  for (let attempt = 1; attempt <= 4; attempt += 1) {
    try { return await action(); }
    catch (error) {
      lastError = error;
      if (attempt === 4) break;
      const wait = 1000 * 2 ** (attempt - 1);
      console.error(`${label} failed (${error.message}); retrying in ${wait / 1000}s`);
      await new Promise((resolve) => setTimeout(resolve, wait));
    }
  }
  throw lastError;
}

async function ensureCollection(size) {
  const info = await qdrant('GET', `/collections/${encodeURIComponent(collection)}`);
  if (info.ok) {
    const vectors = info.payload?.result?.config?.params?.vectors;
    const existing = typeof vectors === 'number' ? vectors : vectors?.size;
    if (Number(existing) !== size) {
      fail(`Collection ${collection} already exists with ${existing} dimensions but the chunks have ${size}. Nothing was written.`);
    }
    return 'existing';
  }
  if (info.status !== 404) throw new Error(`reading the collection returned ${info.status}: ${info.text.slice(0, 200)}`);
  const created = await qdrant('PUT', `/collections/${encodeURIComponent(collection)}`, { vectors: { size, distance: 'Cosine' } });
  if (!created.ok) throw new Error(`creating the collection returned ${created.status}: ${created.text.slice(0, 200)}`);
  return 'created';
}

async function ensureIndex(field) {
  const response = await qdrant('PUT', `/collections/${encodeURIComponent(collection)}/index?wait=true`, { field_name: field, field_schema: 'keyword' });
  if (!response.ok && response.status !== 409) throw new Error(`indexing ${field} returned ${response.status}: ${response.text.slice(0, 200)}`);
}

const round = (vector) => vector.map((value) => Math.round(value * 1e6) / 1e6);

async function main() {
  const shape = { dimensions: 0, chunks: 0 };
  await runQuery(
    "SELECT json_build_object('dimensions', dimensions, 'chunks', chunks) FROM (SELECT cardinality(embedding) AS dimensions, count(*) AS chunks FROM knowledge_chunks GROUP BY 1 ORDER BY 2 DESC) shape",
    (line) => {
      const row = JSON.parse(line);
      if (shape.chunks === 0) { shape.dimensions = row.dimensions; shape.chunks = row.chunks; }
    });
  if (!shape.chunks || !shape.dimensions) fail('knowledge_chunks is empty; nothing to ingest.');
  const total = Number.isInteger(rowLimit) && rowLimit > 0 ? Math.min(rowLimit, shape.chunks) : shape.chunks;
  console.log(`Source: ${shape.chunks} chunks of ${shape.dimensions} dimensions.`);

  console.log(`Collection ${collection}: ${await ensureCollection(shape.dimensions)}.`);
  await ensureIndex('profile');
  await ensureIndex('source_id');

  const limit = total < shape.chunks ? ` LIMIT ${total}` : '';
  let batch = [];
  let sent = 0;
  let uploads = 0;
  const started = Date.now();

  const flush = async () => {
    if (batch.length === 0) return;
    const points = batch;
    batch = [];
    await retrying(`upload of ${points.length} points`, async () => {
      const response = await qdrant('PUT', `/collections/${encodeURIComponent(collection)}/points?wait=false`, { points });
      if (!response.ok) throw new Error(`${response.status}: ${response.text.slice(0, 200)}`);
    });
    sent += points.length;
    uploads += 1;
    if (uploads % 10 === 0) {
      const seconds = Math.max(1, Math.round((Date.now() - started) / 1000));
      console.log(`Upserted ${sent} / ${total} points (${Math.round(sent / seconds)}/s)`);
    }
  };

  await runQuery(`
    SELECT json_build_object(
      'id', c.id::text,
      'vector', c.embedding,
      'source_id', c.source_id::text,
      'profile', c.profile,
      'page', c.page_number,
      'chunk', c.chunk_number,
      'title', coalesce(s.title, ''),
      'category', coalesce(s.category, ''),
      'content', c.content)::text
    FROM knowledge_chunks c
    JOIN knowledge_sources s ON s.source_id = c.source_id
    ORDER BY c.id${limit}`, async (line) => {
    const row = JSON.parse(line);
    if (!Array.isArray(row.vector) || row.vector.length !== shape.dimensions) throw new Error(`chunk ${row.id} has an unexpected vector length`);
    batch.push({
      id: row.id,
      vector: round(row.vector),
      payload: {
        source_id: row.source_id,
        profile: row.profile,
        page_number: row.page,
        chunk_number: row.chunk,
        title: row.title,
        category: row.category,
        content: row.content
      }
    });
    if (batch.length >= batchSize) await flush();
  });
  await flush();

  const count = await qdrant('POST', `/collections/${encodeURIComponent(collection)}/points/count`, { exact: true });
  const stored = count.ok ? count.payload?.result?.count : null;
  console.log(`Done. Upserted ${sent} points; the collection now reports ${stored ?? 'an unknown number of'} points.`);
  if (stored !== null && stored < sent) console.error('The collection holds fewer points than were sent; run the script again, it is safe to repeat.');
}

main().catch((error) => { console.error(error.message); process.exit(1); });
