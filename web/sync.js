// Supabase 호출 + 오프라인 위치 큐.
// 위치·북마크는 "디코딩된 문자열의 UTF-16 인덱스"로 PC와 같은 정의를 쓴다.

import { SUPABASE_URL, SUPABASE_ANON_KEY } from "./config.js";

export const DEVICE = "모바일";

export const configured = Boolean(SUPABASE_URL && SUPABASE_ANON_KEY);

export const sb = configured
  ? window.supabase.createClient(SUPABASE_URL, SUPABASE_ANON_KEY, {
      auth: { persistSession: true, autoRefreshToken: true },
    })
  : null;

const BUCKET = "book-content";
const CONTENT_CACHE = "bv-content-v1";


function check({ data, error }) {
  if (error) throw error;
  return data;
}


// =========================================================
// LIBRARY
// =========================================================

export async function fetchLibrary() {
  const [books, progress] = await Promise.all([
    sb.from("books")
      .select("id,title,text_length,storage_path,uploaded_hash")
      .is("deleted_at", null)
      .not("storage_path", "is", null)
      .then(check),
    sb.from("progress")
      .select("book_id,position,text_length,device,updated_at")
      .then(check),
  ]);

  const library = { books, progress, fetchedAt: Date.now() };

  // 지하철에서도 서재 목록은 보이도록
  try { localStorage.setItem("bv:library", JSON.stringify(library)); } catch {}

  return library;
}


export function cachedLibrary() {
  try { return JSON.parse(localStorage.getItem("bv:library")) || null; } catch { return null; }
}


export async function fetchProgress(bookId) {
  const rows = await sb.from("progress")
    .select("book_id,position,text_length,device,updated_at")
    .eq("book_id", bookId)
    .then(check);

  return rows[0] || null;
}


// =========================================================
// CONTENT — 한 번 연 책은 Cache Storage에 남겨 오프라인에서도 연다
// =========================================================

function cacheKey(book) {
  return new Request(`./__content/${book.id}?h=${book.uploaded_hash}`);
}


export async function loadContent(book) {
  let cache = null;

  try { cache = await caches.open(CONTENT_CACHE); } catch {}

  if (cache) {
    const hit = await cache.match(cacheKey(book));
    if (hit) return stripBom(await hit.text());

    // 같은 책의 옛 버전이 남아 있으면 오프라인일 때 그거라도 보여 준다
    if (!navigator.onLine) {
      const old = (await cache.keys()).find(r => r.url.includes(`/__content/${book.id}?`));
      if (old) return stripBom(await (await cache.match(old)).text());
    }
  }

  const blob = check(await sb.storage.from(BUCKET).download(book.storage_path));
  const text = await blob.text();

  if (cache) {
    for (const r of await cache.keys()) {
      if (r.url.includes(`/__content/${book.id}?`)) await cache.delete(r);
    }
    await cache.put(cacheKey(book), new Response(text, {
      headers: { "Content-Type": "text/plain; charset=utf-8" },
    }));
  }

  return stripBom(text);
}


// PC의 File.ReadAllText는 BOM을 떼고 읽는다. 여기서도 떼야 인덱스가 맞는다.
// \r\n은 절대 정규화하지 않는다 — 바꾸는 순간 이후 모든 인덱스가 밀린다.
function stripBom(text) {
  return text.charCodeAt(0) === 0xfeff ? text.slice(1) : text;
}


// =========================================================
// PROGRESS — 로컬에 먼저 쓰고, 온라인일 때 올린다
// =========================================================

const progressKey = id => `bv:progress:${id}`;


export function getLocalProgress(bookId) {
  try { return JSON.parse(localStorage.getItem(progressKey(bookId))) || null; } catch { return null; }
}


function writeLocalProgress(bookId, value) {
  try { localStorage.setItem(progressKey(bookId), JSON.stringify(value)); } catch {}
}


// 이 기기에서 읽었다
export function setLocalProgress(bookId, position, textLength) {
  const prev = getLocalProgress(bookId);
  writeLocalProgress(bookId, {
    position,
    textLength,
    updatedAt: Date.now(),
    pushedAt: prev?.pushedAt ?? 0,
  });
}


// 다른 기기의 위치를 받아들였다 — 다시 올릴 필요 없음
export function acceptRemoteProgress(row) {
  const at = Date.parse(row.updated_at);
  writeLocalProgress(row.book_id, {
    position: row.position,
    textLength: row.text_length,
    updatedAt: at,
    pushedAt: at,
  });
}


export function isRemoteNewer(row) {
  const local = getLocalProgress(row.book_id);
  return !local || Date.parse(row.updated_at) > local.updatedAt + 1;
}


let flushing = null;

// 서버 함수가 더 새로운 값만 반영하므로 늦게 도착한 옛 위치가 최신을 덮지 못한다
export function flushProgress() {
  if (!sb || flushing) return flushing;

  flushing = (async () => {
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const key = localStorage.key(i);
        if (!key?.startsWith("bv:progress:")) continue;

        const bookId = key.slice("bv:progress:".length);
        const p = getLocalProgress(bookId);
        if (!p || p.updatedAt === p.pushedAt) continue;

        check(await sb.rpc("save_progress", {
          p_book_id: bookId,
          p_position: p.position,
          p_text_length: p.textLength ?? 0,
          p_device: DEVICE,
          p_updated_at: new Date(p.updatedAt).toISOString(),
        }));

        // 올리는 동안 또 바뀌었으면 pushedAt만 옛 값으로 남아 다음에 다시 올라간다
        const now = getLocalProgress(bookId);
        if (now) writeLocalProgress(bookId, { ...now, pushedAt: p.updatedAt });
      }
    } catch {
      // 오프라인 — 다음 기회에
    } finally {
      flushing = null;
    }
  })();

  return flushing;
}


// =========================================================
// BOOKMARKS — 물리 삭제 없이 deleted_at tombstone
// =========================================================

export async function fetchBookmarks(bookId) {
  return sb.from("bookmarks")
    .select("id,book_id,title,position,deleted_at,updated_at")
    .eq("book_id", bookId)
    .is("deleted_at", null)
    .order("position")
    .then(check);
}


export async function addBookmark(bookId, title, position) {
  const now = new Date().toISOString();
  const row = {
    id: crypto.randomUUID(),
    book_id: bookId,
    title,
    position,
    created_at: now,
    updated_at: now,
  };
  check(await sb.from("bookmarks").insert(row));
  return row;
}


export async function deleteBookmark(id) {
  const now = new Date().toISOString();
  check(await sb.from("bookmarks").update({ deleted_at: now, updated_at: now }).eq("id", id));
}


// =========================================================
// REALTIME
// =========================================================

export function subscribe({ onProgress, onBookmarks, onBooks }) {
  const channel = sb.channel("book-viewer-sync")
    .on("postgres_changes", { event: "*", schema: "public", table: "progress" },
        payload => payload.new && onProgress(payload.new))
    .on("postgres_changes", { event: "*", schema: "public", table: "bookmarks" },
        payload => onBookmarks(payload.new || payload.old))
    .on("postgres_changes", { event: "*", schema: "public", table: "books" },
        () => onBooks())
    .subscribe();

  return () => sb.removeChannel(channel);
}
