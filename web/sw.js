// 앱셸 캐시. 오프라인이어도 앱이 열리고, 한 번 연 책은 읽을 수 있다.
// (책 본문은 app이 Cache Storage "bv-content-v1"에 직접 넣는다 — 여기서 건드리지 않는다)
//
// 셸 파일을 고치면 VERSION을 올린다. 그래야 폰이 새 파일을 받는다.

const VERSION = "bv-shell-v7";

const SHELL = [
  "./",
  "./index.html",
  "./style.css",
  "./app.js",
  "./reader.js",
  "./pager.js",
  "./sync.js",
  "./config.js",
  "./vendor/supabase.js",
  "./manifest.webmanifest",
  "./icon-192.png",
  "./icon-512.png",
];


self.addEventListener("install", event => {
  event.waitUntil(
    caches.open(VERSION)
      .then(cache => cache.addAll(SHELL))
      .then(() => self.skipWaiting()));
});


self.addEventListener("activate", event => {
  event.waitUntil(
    caches.keys()
      .then(keys => Promise.all(
        keys
          .filter(k => k.startsWith("bv-shell-") && k !== VERSION)
          .map(k => caches.delete(k))))
      .then(() => self.clients.claim()));
});


// 같은 출처의 셸 파일만 처리한다. Supabase API · Storage 요청은 그대로 통과시킨다.
// 네트워크 우선 → 실패하면 캐시. 배포한 수정이 바로 반영되고, 오프라인에서도 열린다.
self.addEventListener("fetch", event => {
  const request = event.request;
  const url = new URL(request.url);

  if (request.method !== "GET" || url.origin !== self.location.origin) return;

  event.respondWith(
    fetch(request)
      .then(response => {
        if (response.ok) {
          const copy = response.clone();
          caches.open(VERSION).then(cache => cache.put(request, copy));
        }
        return response;
      })
      .catch(() =>
        caches.match(request, { ignoreSearch: true })
          .then(hit => hit || caches.match("./index.html"))));
});
