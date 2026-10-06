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
// MEMBERSHIP — 마스터 계정이 승인해야 서재와 도서관이 열린다
// =========================================================

export async function fetchMembership() {
  const { data: { session } } = await sb.auth.getSession();
  if (!session) return null;

  const rows = await sb.from("members")
    .select("user_id,email,status,is_master")
    .eq("user_id", session.user.id)
    .then(check);

  const me = rows[0] || { status: "pending", is_master: false };
  return { userId: session.user.id, status: me.status, isMaster: me.status === "approved" && me.is_master };
}


// 마스터만 — 마스터 자신을 뺀 가입자 전부
export async function fetchMembers() {
  return sb.from("members")
    .select("user_id,email,status,created_at")
    .eq("is_master", false)
    .order("created_at", { ascending: false })
    .then(check);
}


export async function setMemberStatus(userId, status) {
  check(await sb.rpc("set_member_status", { p_user_id: userId, p_status: status }));
}


// =========================================================
// LIBRARY — 내 서재(shelf) + 도서관(공개된 책)
// =========================================================

export async function fetchLibrary() {
  const { data: { session } } = await sb.auth.getSession();
  const userId = session?.user.id;

  const [visible, shelf, progress, members] = await Promise.all([
    // 내가 볼 수 있는 책 전부 — 내가 올린 것 · 도서관 · 내 서재
    sb.from("books")
      .select("id,user_id,is_public,title,text_length,storage_path,uploaded_hash")
      .is("deleted_at", null)
      .not("storage_path", "is", null)
      .then(check),
    sb.from("shelf")
      .select("book_id")
      .is("removed_at", null)
      .then(check),
    sb.from("progress")
      .select("book_id,position,text_length,device,updated_at")
      .then(check),
    sb.from("members")
      .select("user_id,email")
      .then(check),
  ]);

  const mine = new Set(shelf.map(x => x.book_id));
  const emails = Object.fromEntries(members.map(m => [m.user_id, m.email]));
  const owner = id => id === userId ? "나" : (emails[id] || "").split("@")[0];

  const books = visible.filter(b => mine.has(b.id))
    .map(b => ({ ...b, mine: b.user_id === userId }));

  const catalog = visible.filter(b => b.is_public)
    .map(b => ({ ...b, mine: b.user_id === userId, inShelf: mine.has(b.id), owner: owner(b.user_id) }))
    .sort((a, b) => a.title.localeCompare(b.title, "ko"));

  const library = { books, catalog, progress, fetchedAt: Date.now() };

  // 지하철에서도 서재 목록은 보이도록
  try { localStorage.setItem("bv:library", JSON.stringify(library)); } catch {}

  return library;
}


export function cachedLibrary() {
  try {
    const library = JSON.parse(localStorage.getItem("bv:library"));
    return library ? { catalog: [], ...library } : null;
  } catch {
    return null;
  }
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


// =========================================================
// UPLOAD — 폰에서 txt를 골라 서재에 올린다
// =========================================================

// 옛날 txt는 EUC-KR이 많다. UTF-8로 엄격하게 읽어 보고 깨지면 EUC-KR로 읽는다.
// 어느 쪽이든 올리는 것은 UTF-8(BOM 없음)이라, PC는 받은 사본을 그대로 읽어
// 글자 하나까지 같은 문자열 → 같은 인덱스를 보게 된다.
function decodeText(buffer) {
  const b = new Uint8Array(buffer);
  if (b[0] === 0xff && b[1] === 0xfe) return new TextDecoder("utf-16le").decode(b);
  if (b[0] === 0xfe && b[1] === 0xff) return new TextDecoder("utf-16be").decode(b);
  try {
    return new TextDecoder("utf-8", { fatal: true }).decode(b);
  } catch {
    return new TextDecoder("euc-kr").decode(b);
  }
}


// PC BookContentService.Hash와 같은 정의: SHA-256(UTF-8 바이트), 소문자 hex
async function sha256Hex(bytes) {
  const digest = await crypto.subtle.digest("SHA-256", bytes);
  return [...new Uint8Array(digest)].map(x => x.toString(16).padStart(2, "0")).join("");
}


export class DuplicateBookError extends Error {}


// 도서관에 이미 있는 책이었다 — 새로 올리지 않고 내 서재로 가져왔다
export class AddedFromCatalogError extends Error {}


export async function uploadBook(file) {
  const text = stripBom(decodeText(await file.arrayBuffer()));
  const bytes = new TextEncoder().encode(text);
  const hash = await sha256Hex(bytes);
  const title = file.name.replace(/\.[^.]+$/, "");

  const { data: { session } } = await sb.auth.getSession();
  const userId = session.user.id;

  // 같은 내용의 책이 이미 있으면 새로 만들지 않는다.
  // 내가 볼 수 있는 책(내가 올린 것 · 도서관 · 내 서재)만 보인다.
  const existing = await sb.from("books")
    .select("id,user_id,storage_path")
    .eq("content_hash", hash)
    .is("deleted_at", null)
    .then(check);

  const shelf = existing.length
    ? await sb.from("shelf").select("book_id").is("removed_at", null)
        .in("book_id", existing.map(x => x.id)).then(check)
    : [];

  if (shelf.length && existing.find(x => x.id === shelf[0].book_id)?.storage_path) {
    throw new DuplicateBookError(title);
  }

  // 내가 올렸다가 서재에서 뺀 책이거나 도서관에 있는 책 → 그 책을 내 서재로
  const uploaded = existing.find(x => x.storage_path);
  if (uploaded) {
    check(await sb.rpc("add_to_shelf", { p_book_id: uploaded.id }));
    throw new AddedFromCatalogError(title);
  }

  // 본문 업로드가 중간에 실패해 행만 남은 내 책은 그 행을 이어서 쓴다
  const partial = existing.find(x => x.user_id === userId);
  const id = partial?.id ?? crypto.randomUUID();

  if (!partial) {
    check(await sb.from("books").insert({
      id,
      title,
      content_hash: hash,
      text_length: text.length,
    }));
  }

  const path = `${userId}/${id}.txt`;

  check(await sb.storage.from(BUCKET).upload(path, new Blob([bytes], {
    type: "text/plain;charset=utf-8",
  }), { upsert: true, contentType: "text/plain;charset=utf-8" }));

  const now = new Date().toISOString();
  check(await sb.from("books").update({
    title,
    storage_path: path,
    uploaded_hash: hash,
    updated_at: now,
  }).eq("id", id));

  // 방금 올린 책은 다시 받지 않고 바로 열리게
  try {
    const cache = await caches.open(CONTENT_CACHE);
    await cache.put(cacheKey({ id, uploaded_hash: hash }), new Response(text, {
      headers: { "Content-Type": "text/plain; charset=utf-8" },
    }));
  } catch {}

  return { id, title };
}


// 아무도 갖고 있지 않게 되어 서버가 지운 책의 본문. 실패해도 목록에는 영향이 없다
async function removeOrphan(path) {
  if (path) await sb.storage.from(BUCKET).remove([path]).catch(() => {});
}


// 도서관에서 내 서재로
export async function addToShelf(bookId) {
  check(await sb.rpc("add_to_shelf", { p_book_id: bookId }));
}


// 도서관에 공개 / 도서관에서 삭제 — 올린 사람만. 내려도 이미 가져간 사람의 서재에는 남는다
export async function setPublic(bookId, isPublic) {
  await removeOrphan(check(await sb.rpc("set_book_public", { p_book_id: bookId, p_public: isPublic })));
}


// 내 서재에서 뺀다 — 도서관과 다른 사람의 서재는 그대로 (PC도 다음 동기화 때 뺀다).
// 아무도 갖고 있지 않게 되면 서버가 책을 지우고 본문 경로를 돌려준다.
export async function removeBook(book) {
  await removeOrphan(check(await sb.rpc("remove_from_shelf", { p_book_id: book.id })));

  try {
    const cache = await caches.open(CONTENT_CACHE);
    for (const r of await cache.keys()) {
      if (r.url.includes(`/__content/${book.id}?`)) await cache.delete(r);
    }
  } catch {}

  try { localStorage.removeItem(progressKey(book.id)); } catch {}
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
  if (!sb) return Promise.resolve();
  if (flushing) return flushing;

  // 해제는 반드시 .finally()로 — 올릴 것이 없으면 async 본문이 await 없이 끝나는데,
  // 본문 안의 finally에서 null로 돌리면 그게 아래 대입보다 먼저 실행되어
  // 이미 끝난 Promise가 flushing에 영영 남고, 이후 모든 호출이 아무것도 올리지 않는다.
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
    }
  })().finally(() => {
    flushing = null;
  });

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

export function subscribe({ onProgress, onBookmarks, onBooks, onMembers }) {
  const channel = sb.channel("book-viewer-sync")
    .on("postgres_changes", { event: "*", schema: "public", table: "progress" },
        payload => payload.new && onProgress(payload.new))
    .on("postgres_changes", { event: "*", schema: "public", table: "bookmarks" },
        payload => onBookmarks(payload.new || payload.old))
    .on("postgres_changes", { event: "*", schema: "public", table: "books" },
        () => onBooks())
    .on("postgres_changes", { event: "*", schema: "public", table: "shelf" },
        () => onBooks())
    .on("postgres_changes", { event: "*", schema: "public", table: "members" },
        () => onMembers())
    .subscribe();

  return () => sb.removeChannel(channel);
}
