// 로그인 · 서재 목록 · 리더 화면 전환
//
// 동기화 규칙은 PC와 같다 (docs/SYNC-PLAN.md)
// - 위치는 updated_at이 최신인 쪽이 이긴다
// - 읽는 도중에 다른 기기의 위치가 오면 자동으로 점프하지 않고 배너로 묻는다
// - 오프라인이어도 읽기는 계속되고, 위치는 로컬에 쌓였다가 연결되면 올라간다

import {
  sb, configured, DEVICE,
  fetchLibrary, cachedLibrary, fetchProgress, loadContent,
  getLocalProgress, setLocalProgress, acceptRemoteProgress, isRemoteNewer, flushProgress,
  fetchBookmarks, addBookmark, deleteBookmark, subscribe,
  uploadBook, DuplicateBookError, removeBook,
} from "./sync.js";
import { Reader, clearSearchMark } from "./reader.js";
import { PagedReader } from "./pager.js";

const $ = id => document.getElementById(id);

const state = {
  library: null,        // { books, progress }
  book: null,           // 열려 있는 책 (books 행)
  reader: null,
  scrolledSinceOpen: false,
  pendingRemote: null,  // 배너가 묻고 있는 progress 행
  bookmarks: [],
  search: { query: "", hits: [], index: -1 },
  unsubscribe: null,
};


// =========================================================
// VIEWS
// =========================================================

function show(view) {
  for (const id of ["view-setup", "view-login", "view-library", "view-reader"]) {
    $(id).hidden = id !== view;
  }
}


let toastTimer = 0;

function toast(message) {
  const el = $("toast");
  el.textContent = message;
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => (el.hidden = true), 2500);
}


function describe(error) {
  const code = error?.code || "";
  if (code === "invalid_credentials") return "이메일 또는 비밀번호가 올바르지 않습니다.";
  if (code === "email_not_confirmed") return "이메일 인증이 아직 완료되지 않았습니다. 받은 메일의 링크를 눌러 주세요.";
  if (code === "user_already_exists") return "이미 가입된 이메일입니다.";
  if (code === "weak_password") return "비밀번호가 너무 짧습니다 (6자 이상).";
  if (!navigator.onLine) return "오프라인입니다.";
  return error?.message || String(error);
}


// =========================================================
// THEME / FONT
// =========================================================

function toggleTheme() {
  const next = document.documentElement.dataset.theme === "light" ? "dark" : "light";
  const apply = () => {
    document.documentElement.dataset.theme = next;
    document.querySelector('meta[name="theme-color"]').content = next === "light" ? "#f5f5f5" : "#181818";
  };
  state.reader ? state.reader.relayout(apply) : apply();
  try { localStorage.setItem("bv:theme", next); } catch {}
}


function fontSize() {
  const v = Number(localStorage.getItem("bv:font-size"));
  return v >= 12 && v <= 32 ? v : 18;
}


function changeFontSize(delta) {
  const next = Math.max(12, Math.min(32, fontSize() + delta));
  state.reader.relayout(() => {
    document.documentElement.style.setProperty("--reader-font-size", `${next}px`);
  });
  try { localStorage.setItem("bv:font-size", String(next)); } catch {}
}


// =========================================================
// AUTH
// =========================================================

async function signIn(event) {
  event.preventDefault();
  const email = $("login-email").value.trim();
  const password = $("login-password").value;
  $("login-message").textContent = "로그인 중…";

  const { error } = await sb.auth.signInWithPassword({ email, password });
  $("login-message").textContent = error ? describe(error) : "";
}


async function signUp() {
  const email = $("login-email").value.trim();
  const password = $("login-password").value;
  if (!email || password.length < 6) {
    $("login-message").textContent = "이메일과 6자 이상의 비밀번호를 입력해 주세요.";
    return;
  }
  $("login-message").textContent = "가입 중…";

  const { data, error } = await sb.auth.signUp({
    email,
    password,
    options: { emailRedirectTo: location.href.split("#")[0] },
  });

  $("login-message").textContent = error
    ? describe(error)
    : data.session ? "" : "확인 메일을 보냈습니다. 메일의 링크를 누른 뒤 로그인해 주세요.";
}


async function signOut() {
  if (!confirm("로그아웃할까요? 이 기기에 받아 둔 책은 남아 있습니다.")) return;
  await flushProgress();
  await sb.auth.signOut();
}


// =========================================================
// LIBRARY
// =========================================================

function percentOf(position, length) {
  return length > 0 ? Math.max(0, Math.min(100, (position / length) * 100)) : 0;
}


function relativeTime(ms) {
  const diff = (Date.now() - ms) / 1000;
  if (diff < 60) return "방금";
  if (diff < 3600) return `${Math.floor(diff / 60)}분 전`;
  if (diff < 86400) return `${Math.floor(diff / 3600)}시간 전`;
  return `${Math.floor(diff / 86400)}일 전`;
}


// 원격과 로컬 중 더 최신인 위치
function effectiveProgress(book) {
  const remote = state.library?.progress.find(p => p.book_id === book.id);
  const local = getLocalProgress(book.id);
  const remoteAt = remote ? Date.parse(remote.updated_at) : 0;

  if (local && local.updatedAt >= remoteAt) {
    return { position: local.position, at: local.updatedAt, device: DEVICE };
  }
  if (remote) {
    return { position: remote.position, at: remoteAt, device: remote.device };
  }
  return null;
}


function renderLibrary() {
  const list = $("book-list");
  const books = [...(state.library?.books || [])];

  // 최근에 읽은 책이 위로
  books.sort((a, b) => (effectiveProgress(b)?.at || 0) - (effectiveProgress(a)?.at || 0));

  list.replaceChildren(...books.map(book => {
    const p = effectiveProgress(book);
    const pct = p ? percentOf(p.position, book.text_length) : 0;

    const li = document.createElement("li");
    li.innerHTML = `
      <div class="book-head">
        <div class="book-title"></div>
        <button class="icon book-remove" aria-label="서재에서 제거">✕</button>
      </div>
      <div class="book-meta"></div>
      <div class="meter"><span></span></div>`;
    li.querySelector(".book-title").textContent = book.title;
    li.querySelector(".book-meta").textContent = p
      ? `${pct.toFixed(0)}% · ${p.device === DEVICE ? "📱" : "💻"} ${relativeTime(p.at)}`
      : "아직 읽지 않음";
    li.querySelector(".meter span").style.width = `${pct}%`;
    li.addEventListener("click", () => (location.hash = `#/book/${book.id}`));
    li.querySelector(".book-remove").addEventListener("click", event => {
      event.stopPropagation();
      confirmRemoveBook(book);
    });
    return li;
  }));

  $("library-empty").hidden = books.length > 0;
}


async function refreshLibrary() {
  $("library-status").textContent = "불러오는 중…";
  try {
    await flushProgress();
    state.library = await fetchLibrary();
    $("library-status").textContent = "";
  } catch (error) {
    state.library ??= cachedLibrary();
    $("library-status").textContent = `오프라인 — 저장된 목록을 보여 줍니다. (${describe(error)})`;
  }
  renderLibrary();
}


// PC의 "서재에서 제거"와 같은 의미 — 원본 파일은 건드리지 않는다
async function confirmRemoveBook(book) {
  if (!confirm(`'${book.title}'을(를) 서재에서 제거할까요?\n\n` +
               "PC를 포함한 모든 기기의 서재에서 빠지고, 북마크와 읽던 위치도 함께 사라집니다.\n" +
               "PC에 있는 원본 txt 파일은 삭제되지 않습니다.")) {
    return;
  }

  try {
    await removeBook(book);
    state.library.books = state.library.books.filter(b => b.id !== book.id);
    renderLibrary();
    toast("서재에서 제거했습니다.");
  } catch (error) {
    toast(`제거하지 못했습니다. ${describe(error)}`);
  }
}


// 여러 권을 골라도 한 권씩 순서대로 올린다 (폰 메모리 · 회선 배려)
async function addBooks(files) {
  if (!files.length) return;
  if (!navigator.onLine) {
    toast("책 추가는 온라인에서만 할 수 있습니다.");
    return;
  }

  const added = [];
  const skipped = [];
  const failed = [];

  for (const [i, file] of [...files].entries()) {
    $("library-status").textContent = `올리는 중… (${i + 1}/${files.length}) ${file.name}`;
    try {
      added.push((await uploadBook(file)).title);
    } catch (error) {
      if (error instanceof DuplicateBookError) skipped.push(error.message);
      else failed.push(`${file.name}: ${describe(error)}`);
    }
  }

  const parts = [];
  if (added.length) parts.push(`${added.length}권 추가`);
  if (skipped.length) parts.push(`이미 있는 책 ${skipped.length}권 건너뜀`);
  if (failed.length) parts.push(`실패 ${failed.length}권 — ${failed.join(", ")}`);
  toast(parts.join(" · "));

  await refreshLibrary();
  if (failed.length) $("library-status").textContent = `실패: ${failed.join(", ")}`;
}


// =========================================================
// READER
// =========================================================

async function openBook(bookId) {
  if (!state.library) {
    state.library = cachedLibrary();
    try { state.library = await fetchLibrary(); } catch {}
  }

  const book = state.library?.books.find(b => b.id === bookId);
  if (!book) {
    toast("책을 찾을 수 없습니다.");
    location.hash = "#/";
    return;
  }

  closeReader();
  show("view-reader");
  $("loading").hidden = false;
  $("view-reader").classList.add("immersive");
  $("reader-title").textContent = book.title;

  let text;
  try {
    text = await loadContent(book);
  } catch (error) {
    $("loading").hidden = true;
    toast(`본문을 받을 수 없습니다. ${describe(error)}`);
    location.hash = "#/";
    return;
  }

  // 받는 사이에 다른 책으로 넘어갔다
  if (location.hash !== `#/book/${bookId}`) return;

  state.book = book;
  state.scrolledSinceOpen = false;

  const reader = createReader();
  reader.setText(text);
  state.reader = reader;

  // 로컬과 원격 중 더 최신 위치에서 시작
  try {
    const remote = await fetchProgress(book.id);
    if (remote && isRemoteNewer(remote)) acceptRemoteProgress(remote);
  } catch {}

  reader.jumpTo(getLocalProgress(book.id)?.position ?? 0);
  updateProgressUi();
  $("loading").hidden = true;

  loadBookmarks();
}


// =========================================================
// 책 모드 — 쪽 넘기기 (넓은 화면은 두 쪽 펼침)
// =========================================================

function isPaged() {
  try { return localStorage.getItem("bv:paged") === "1"; } catch { return false; }
}


function createReader() {
  const paged = isPaged();
  $("scroller").hidden = paged;
  $("pager").hidden = !paged;
  $("paged-button").setAttribute("aria-pressed", String(paged));

  return paged
    ? new PagedReader($("pager"), onUserScroll, { onTap: toggleChrome })
    : new Reader($("scroller"), $("content"), onUserScroll);
}


// 보던 글자를 그대로 두고 리더만 바꿔 끼운다
function togglePaged() {
  const next = !isPaged();
  try { localStorage.setItem("bv:paged", next ? "1" : "0"); } catch {}

  if (!state.reader) {
    $("paged-button").setAttribute("aria-pressed", String(next));
    return;
  }

  const position = state.reader.topPosition();
  const text = state.reader.text;
  state.reader.destroy();

  const reader = createReader();
  reader.setText(text);
  state.reader = reader;
  reader.jumpTo(position);
  updateProgressUi();

  toast(next ? "책 모드 — 좌우로 넘기세요" : "스크롤 모드");
}


// 본문을 톡 치면 위아래 막대를 보이고 숨긴다 (글자 선택 중일 때는 제외)
function toggleChrome() {
  if (String(getSelection()) !== "") return;
  $("view-reader").classList.toggle("immersive");
  $("sheet").hidden = true;
  $("search-sheet").hidden = true;
}


function closeReader() {
  hideBanner();
  $("sheet").hidden = true;
  resetSearch();
  if (state.reader) {
    // 아직 위치를 잡기 전(본문 받는 중)이면 topPosition()이 0이다 — 저장하면 처음으로 되돌아간다
    if (state.reader.ready) savePosition(state.reader.topPosition(), false);
    state.reader.destroy();
  }
  state.reader = null;
  state.book = null;
  flushProgress();
}


let pushTimer = 0;

function savePosition(position, userInitiated = true) {
  if (!state.book) return;

  const local = getLocalProgress(state.book.id);
  if (local && local.position === position) return;

  setLocalProgress(state.book.id, position, state.reader.length);
  if (userInitiated) state.scrolledSinceOpen = true;

  // 스크롤마다 요청을 쏘지 않는다
  clearTimeout(pushTimer);
  pushTimer = setTimeout(flushProgress, 5000);
}


let saveFrame = 0;

function onUserScroll(position) {
  cancelAnimationFrame(saveFrame);
  saveFrame = requestAnimationFrame(() => {
    savePosition(position);
    updateProgressUi();
  });
}


function updateProgressUi() {
  if (!state.reader) return;
  const pct = percentOf(state.reader.topPosition(), state.reader.length);
  $("reader-percent").textContent = `${pct.toFixed(0)}%`;
  $("reader-progress").textContent = `읽기 진행률 ${pct.toFixed(0)}%`;
  if (document.activeElement !== $("seek")) $("seek").value = String(Math.round(pct * 10));
}


function jumpAndRecord(position) {
  state.reader.jumpTo(position);
  savePosition(position);
  updateProgressUi();
}


// =========================================================
// REMOTE PROGRESS — 자동 점프 금지
// =========================================================

function onRemoteProgress(row) {
  if (state.library) {
    const i = state.library.progress.findIndex(p => p.book_id === row.book_id);
    if (i >= 0) state.library.progress[i] = row;
    else state.library.progress.push(row);
  }

  // 내가 올린 값의 메아리이거나 이미 더 새 위치를 갖고 있다
  if (!isRemoteNewer(row)) return;

  if (!state.book || row.book_id !== state.book.id) {
    acceptRemoteProgress(row);
    if (!$("view-library").hidden) renderLibrary();
    return;
  }

  // 열고 나서 아직 움직이지 않았다면 조용히 따라간다
  if (!state.scrolledSinceOpen) {
    acceptRemoteProgress(row);
    state.reader.jumpTo(row.position);
    updateProgressUi();
    return;
  }

  state.pendingRemote = row;
  const pct = percentOf(row.position, state.reader.length);
  const who = row.device === DEVICE ? "📱 다른 폰" : `💻 ${row.device || "PC"}`;
  $("banner-text").textContent = `${who}에서 ${pct.toFixed(0)}%까지 읽었습니다`;
  $("banner").hidden = false;
}


function hideBanner() {
  state.pendingRemote = null;
  $("banner").hidden = true;
}


function continueRemote() {
  const row = state.pendingRemote;
  hideBanner();
  if (!row || !state.reader) return;
  acceptRemoteProgress(row);
  state.reader.jumpTo(row.position);
  updateProgressUi();
}


// 무시 = "이 기기의 위치가 맞다" → 지금 위치를 최신으로 올린다
function dismissRemote() {
  hideBanner();
  if (!state.book) return;
  setLocalProgress(state.book.id, state.reader.topPosition(), state.reader.length);
  flushProgress();
}


// =========================================================
// BOOKMARKS
// =========================================================

async function loadBookmarks() {
  if (!state.book) return;
  try {
    state.bookmarks = await fetchBookmarks(state.book.id);
    renderBookmarks();
  } catch {}
}


function renderBookmarks() {
  const list = $("bookmark-list");
  const length = state.reader?.length || 1;

  list.replaceChildren(...state.bookmarks.map(bm => {
    const li = document.createElement("li");
    li.innerHTML = `<span class="bm-title"></span><span class="bm-pct"></span><button class="icon" aria-label="삭제">✕</button>`;
    li.querySelector(".bm-title").textContent = `🔖 ${bm.title}`;
    li.querySelector(".bm-pct").textContent = `${percentOf(bm.position, length).toFixed(0)}%`;
    li.querySelector(".bm-title").addEventListener("click", () => {
      $("sheet").hidden = true;
      jumpAndRecord(bm.position);
    });
    li.querySelector("button").addEventListener("click", async () => {
      try {
        await deleteBookmark(bm.id);
        state.bookmarks = state.bookmarks.filter(x => x.id !== bm.id);
        renderBookmarks();
      } catch (error) {
        toast(`삭제하지 못했습니다. ${describe(error)}`);
      }
    });
    return li;
  }));

  $("bookmark-empty").hidden = state.bookmarks.length > 0;
}


// PC와 같은 토글 — 같은 위치에 이미 있으면 지운다
async function toggleBookmark() {
  if (!state.reader) return;
  const position = state.reader.topPosition();
  const existing = state.bookmarks.find(b => b.position === position);

  try {
    if (existing) {
      await deleteBookmark(existing.id);
      state.bookmarks = state.bookmarks.filter(b => b !== existing);
      toast("북마크를 지웠습니다.");
    } else {
      const row = await addBookmark(state.book.id, state.reader.sentenceAt(position), position);
      state.bookmarks = [...state.bookmarks, row].sort((a, b) => a.position - b.position);
      toast("북마크를 저장했습니다.");
    }
    renderBookmarks();
  } catch (error) {
    toast(`북마크는 온라인에서만 바꿀 수 있습니다. ${describe(error)}`);
  }
}


function onRemoteBookmarks(row) {
  if (state.book && row?.book_id === state.book.id) loadBookmarks();
}


// =========================================================
// SEARCH — 본문에서 찾아 그 위치로
// =========================================================

const MAX_HITS = 1000;
const SNIPPET = 30;


function findAll(text, query) {
  const re = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"), "gi");
  const hits = [];
  let m;
  while ((m = re.exec(text)) && hits.length < MAX_HITS) {
    hits.push({ position: m.index, length: m[0].length });
  }
  return hits;
}


function runSearch(event) {
  event?.preventDefault();
  if (!state.reader) return;

  const query = $("search-input").value.trim();
  $("search-input").blur(); // 폰 키보드를 내려 결과가 보이게
  if (!query) return;

  const hits = findAll(state.reader.text, query);
  state.search = { query, hits, index: -1 };

  // 목록은 지금 읽는 곳 다음 결과가 보이게 펼친다
  const top = state.reader.topPosition();
  const next = hits.findIndex(h => h.position >= top);
  renderSearch(next >= 0 ? next : 0);
}


function renderSearch(focus = state.search.index) {
  const { query, hits } = state.search;
  const text = state.reader?.text || "";
  const length = state.reader?.length || 1;

  $("search-status").textContent = !query ? ""
    : !hits.length ? `'${query}' — 찾지 못했습니다.`
    : hits.length >= MAX_HITS ? `${MAX_HITS}개 이상 — 처음 ${MAX_HITS}개만 보여 줍니다.`
    : `${hits.length}개 찾음`;

  const flat = s => s.replace(/[\r\n]+/g, " ");
  const list = $("search-list");
  list.replaceChildren(...hits.map((hit, k) => {
    const from = Math.max(0, hit.position - SNIPPET);
    const to = Math.min(text.length, hit.position + hit.length + SNIPPET);

    const li = document.createElement("li");
    li.innerHTML = `<span class="hit-text"><span></span><mark></mark><span></span></span><span class="bm-pct"></span>`;
    const [before, mark, after] = li.querySelector(".hit-text").children;
    before.textContent = (from > 0 ? "…" : "") + flat(text.slice(from, hit.position)).trimStart();
    mark.textContent = flat(text.slice(hit.position, hit.position + hit.length));
    after.textContent = flat(text.slice(hit.position + hit.length, to)).trimEnd() + (to < text.length ? "…" : "");
    li.querySelector(".bm-pct").textContent = `${percentOf(hit.position, length).toFixed(0)}%`;
    li.classList.toggle("current", k === state.search.index);
    li.addEventListener("click", () => {
      $("search-sheet").hidden = true;
      goToHit(k);
    });
    return li;
  }));

  list.children[focus]?.scrollIntoView({ block: "center" });
}


function goToHit(k) {
  const { hits } = state.search;
  if (!state.reader || !hits.length) return;

  k = (k + hits.length) % hits.length; // 끝에서 처음으로 돌아간다
  state.search.index = k;
  state.reader.reveal(hits[k].position, hits[k].length);
  savePosition(state.reader.topPosition());
  updateProgressUi();

  $("search-count").textContent = `${k + 1} / ${hits.length}`;
  $("search-nav").hidden = false;
  $("view-reader").classList.add("immersive");
}


function openSearch() {
  $("sheet").hidden = true;
  $("search-sheet").hidden = false;
  renderSearch();
  if (!state.search.query) $("search-input").focus();
}


function resetSearch() {
  state.search = { query: "", hits: [], index: -1 };
  $("search-input").value = "";
  $("search-list").replaceChildren();
  $("search-status").textContent = "";
  $("search-sheet").hidden = true;
  $("search-nav").hidden = true;
  clearSearchMark();
}


// =========================================================
// ROUTING
// =========================================================

async function route() {
  const { data } = await sb.auth.getSession();

  if (!data.session) {
    closeReader();
    show("view-login");
    return;
  }

  const match = location.hash.match(/^#\/book\/([0-9a-f-]+)$/);

  if (match) {
    if (state.book?.id !== match[1]) await openBook(match[1]);
    return;
  }

  closeReader();
  show("view-library");
  renderLibrary();
  refreshLibrary();
}


function startRealtime() {
  state.unsubscribe?.();
  state.unsubscribe = subscribe({
    onProgress: onRemoteProgress,
    onBookmarks: onRemoteBookmarks,
    onBooks: () => { if (!$("view-library").hidden) refreshLibrary(); },
  });
}


// =========================================================
// BOOT
// =========================================================

function bindEvents() {
  $("login-form").addEventListener("submit", signIn);
  $("signup-button").addEventListener("click", signUp);
  $("logout-button").addEventListener("click", signOut);
  $("refresh-button").addEventListener("click", refreshLibrary);
  $("add-book-button").addEventListener("click", () => $("add-book-input").click());
  $("add-book-input").addEventListener("change", e => {
    const files = [...e.target.files];
    e.target.value = ""; // 같은 파일을 다시 골라도 change가 오도록
    addBooks(files);
  });
  $("theme-button-lib").addEventListener("click", toggleTheme);

  $("back-button").addEventListener("click", () => (location.hash = "#/"));
  $("theme-button").addEventListener("click", toggleTheme);
  $("font-minus").addEventListener("click", () => changeFontSize(-1));
  $("font-plus").addEventListener("click", () => changeFontSize(1));
  $("bookmark-button").addEventListener("click", toggleBookmark);
  $("bookmarks-button").addEventListener("click", () => {
    $("search-sheet").hidden = true;
    $("sheet").hidden = !$("sheet").hidden;
    if (!$("sheet").hidden) loadBookmarks();
  });
  $("sheet-close").addEventListener("click", () => ($("sheet").hidden = true));
  $("search-button").addEventListener("click", openSearch);
  $("search-form").addEventListener("submit", runSearch);
  $("search-close").addEventListener("click", () => ($("search-sheet").hidden = true));
  $("search-prev").addEventListener("click", () => goToHit(state.search.index - 1));
  $("search-next").addEventListener("click", () => goToHit(state.search.index + 1));
  $("search-count").addEventListener("click", openSearch);
  $("search-done").addEventListener("click", resetSearch);
  $("banner-continue").addEventListener("click", continueRemote);
  $("banner-dismiss").addEventListener("click", dismissRemote);

  $("seek").addEventListener("change", e => {
    if (state.reader) jumpAndRecord(Math.floor((Number(e.target.value) / 1000) * state.reader.length));
  });

  $("scroller").addEventListener("click", toggleChrome);
  $("paged-button").addEventListener("click", togglePaged);

  // 폰은 앱을 그냥 닫는 경우가 많다 — 화면이 가려지는 순간이 사실상 주된 저장 시점
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "hidden") {
      if (state.reader?.ready) savePosition(state.reader.topPosition(), false);
      flushProgress();
      return;
    }

    // 다시 보일 때 — 백그라운드에 있던 동안 Realtime이 끊겼을 수 있으므로 직접 확인
    if (state.book) {
      fetchProgress(state.book.id).then(row => row && onRemoteProgress(row)).catch(() => {});
      loadBookmarks();
    } else if (!$("view-library").hidden) {
      refreshLibrary();
    }
  });

  window.addEventListener("online", () => {
    flushProgress();
    if (!$("view-library").hidden) refreshLibrary();
  });

  window.addEventListener("hashchange", route);
}


async function boot() {
  document.documentElement.style.setProperty("--reader-font-size", `${fontSize()}px`);

  if (!configured) {
    show("view-setup");
    return;
  }

  bindEvents();

  const { data } = await sb.auth.getSession();
  let signedIn = Boolean(data.session);
  if (signedIn) startRealtime();

  // SIGNED_IN은 초기 세션 복원 · 탭 재포커스 때도 온다.
  // 로그인 상태가 실제로 바뀐 경우에만 반응해야 책이 두 번 열리지 않는다.
  sb.auth.onAuthStateChange((_event, session) => {
    if (Boolean(session) === signedIn) return;
    signedIn = Boolean(session);

    // onAuthStateChange 안에서 바로 Supabase를 호출하면 교착될 수 있어 한 틱 미룬다
    setTimeout(() => {
      if (session) startRealtime();
      else { state.unsubscribe?.(); state.unsubscribe = null; state.library = null; }
      route();
    }, 0);
  });

  await route();

  if ("serviceWorker" in navigator) {
    navigator.serviceWorker.register("sw.js").catch(() => {});
  }
}

boot();
