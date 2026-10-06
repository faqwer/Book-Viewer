// 책 모드 — 쪽 단위로 넘기며 읽기. 넓은 화면(폴드를 펼친 화면 등)은 두 쪽 펼침.
//
// 위치 정의는 스크롤 모드와 같은 원본 문자열 인덱스이고,
// 책 모드에서는 "지금 펼침면의 첫 글자"를 위치로 쓴다.
//
// 배치: 높이가 고정된 상자에 CSS 다단(column)으로 글을 흘리면 넘치는 글이 오른쪽에
// 단을 계속 만든다. 한 단 = 한 쪽이고, 상자를 펼침면 너비만큼 왼쪽으로 밀어 넘긴다.
// 책 전체를 한 번에 흘리면 폰이 버티지 못하므로 약 2만 자 구간(window)만 배치한다.
// 구간 경계는 미리 정해 둔 지점(되도록 빈 줄)이고, 구간 마지막 쪽은 덜 찰 수 있다.
//
// 바깥에서 위치를 정할 때(책 열기 · 동기화 · 북마크 · 화면 크기 변경)는 구간을
// 그 글자에서 시작해, 펼침면이 정확히 그 글자로 시작하게 한다. 그러지 않으면
// "그 글자가 든 쪽"이 보여 위치가 쪽 단위로 앞당겨지고, 폴드를 접고 펼 때마다
// 저장 위치가 조금씩 앞으로 밀린다.
//
// 책장 넘김: 넘기기 전 쪽들을 복제해 위에 덮어 두고, 실제 본문은 곧바로 다음
// 펼침면으로 옮긴다. 그 위에서 종이 한 장의 모서리가 손가락을 따라 접혀 넘어간다.
// 접힘선 = 원래 모서리와 손가락 위치를 잇는 선분의 수직이등분선. 접힘선 바깥은
// 대칭으로 뒤집혀 뒷면(다음 쪽)이 보이고, 그 자리에는 아래 쪽이 드러난다.
// 각 조각은 clip-path 다각형으로 자르고, 접힘선을 따라 음영 · 그림자를 칠한다.

import { TextBase, markSearch, clearSearchMark } from "./reader.js";

const BLOCK_CHARS = 20000;
const TWO_PAGE_MIN_WIDTH = 600;
const DRAG_START_PX = 12;
const FLICK_PX_PER_MS = 0.4;
const FLIP_MS = 640;

const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)");


export class PagedReader extends TextBase {
  constructor(root, onUserScroll, { onTap } = {}) {
    super();
    this.root = root;
    this.onUserScroll = onUserScroll;
    this.onTap = onTap || (() => {});

    root.innerHTML =
      '<div class="pager-viewport"><div class="pager-flow"></div></div>' +
      '<div class="pager-fx"></div>';
    this.viewport = root.querySelector(".pager-viewport");
    this.flow = root.querySelector(".pager-flow");
    this.fx = root.querySelector(".pager-fx");
    this.range = document.createRange();

    this.bounds = [0];  // 구간 경계 (원본 인덱스, 문단 시작). 마지막 값은 글 길이
    this.winStart = -1; // 지금 배치한 구간 [winStart, winEnd)
    this.winEnd = -1;
    this.lo = 0;        // 구간의 첫 문단
    this.spread = 0;    // 구간 안에서 몇 번째 펼침면인지
    this.spreads = 1;
    this.flip = null;
    this.drag = null;
    this.resizeTimer = 0;
    this.pending = null;  // 화면 크기를 못 잡아 아직 못 간 위치
    this.layoutWait = 0;

    this.handlers = {
      pointerdown: e => this.onPointerDown(e),
      pointermove: e => this.onPointerMove(e),
      pointerup: e => this.onPointerUp(e),
      pointercancel: e => this.onPointerCancel(e),
    };
    for (const [type, fn] of Object.entries(this.handlers)) this.viewport.addEventListener(type, fn);

    this.onKey = this.onKey.bind(this);
    this.onResize = this.onResize.bind(this);
    window.addEventListener("keydown", this.onKey);
    window.addEventListener("resize", this.onResize);
  }


  setText(text) {
    super.setText(text);
    this.bounds = this.splitBounds();
    this.winStart = -1;
    this.winEnd = -1;
  }


  get ready() {
    return this.winStart >= 0;
  }


  splitBounds() {
    const n = this.starts.length;
    const bounds = [0];
    let begin = 0;

    for (let i = 0; i < n - 1; i++) {
      const size = this.paraEnd(i) - begin;
      if (size < BLOCK_CHARS) continue;

      const blank = this.paraEnd(i) - this.starts[i] <= 1; // 빈 줄 (\r만 남은 줄 포함)
      if (blank || size >= BLOCK_CHARS * 1.5) {
        begin = this.starts[i + 1];
        bounds.push(begin);
      }
    }

    bounds.push(this.text.length);
    return bounds;
  }


  // 바깥에서 정한 위치를 경계로 삼는다. 앞뒤로 오가도 같은 구간 · 같은 쪽 나눔이
  // 나오도록 경계 목록 자체에 넣고, 너무 가까운 기존 경계는 지워 짧은 구간을 막는다.
  anchor(pos) {
    if (this.bounds.includes(pos)) return;
    const last = this.text.length;
    this.bounds = this.bounds.filter(b => b === 0 || b === last || Math.abs(b - pos) >= BLOCK_CHARS / 4);
    this.bounds.push(pos);
    this.bounds.sort((a, b) => a - b);
  }


  nextBound(pos) {
    return this.bounds.find(b => b > pos) ?? this.text.length;
  }


  prevBound(pos) {
    let found = 0;
    for (const b of this.bounds) {
      if (b >= pos) break;
      found = b;
    }
    return found;
  }


  // =========================================================
  // 배치
  // =========================================================

  layout() {
    const W = this.viewport.clientWidth;
    const H = this.viewport.clientHeight;
    if (!W || !H) return false;

    const cols = W >= TWO_PAGE_MIN_WIDTH ? 2 : 1;
    const M = cols === 2 ? Math.round(Math.min(56, Math.max(28, W * 0.045))) : 20;

    this.W = W;
    this.H = H;
    this.cols = cols;
    this.M = M;
    this.pageW = W / cols; // 쪽 하나 = 글 단 + 양쪽 여백 = 단 너비 + 단 간격
    this.root.classList.toggle("two", cols === 2);

    const f = this.flow.style;
    f.left = `${M}px`;
    f.width = `${W - 2 * M}px`;
    f.height = `${H}px`;
    f.columnCount = String(cols);
    f.columnGap = `${2 * M}px`;
    return true;
  }


  // 원본 [a, b)를 배치한다. a · b는 문단 중간일 수 있다
  renderWindow(a, b) {
    const frag = document.createDocumentFragment();
    const first = this.indexOf(a);
    const final = b > a ? this.indexOf(b - 1) : first;

    for (let i = first; i <= final; i++) {
      let t = this.text.slice(Math.max(this.starts[i], a), Math.min(this.paraEnd(i), b));
      if (t.endsWith("\r")) t = t.slice(0, -1);
      const p = document.createElement("p");
      p.textContent = t || "​"; // 빈 줄도 높이를 갖게
      frag.appendChild(p);
    }

    this.flow.replaceChildren(frag);
    this.winStart = a;
    this.winEnd = b;
    this.lo = first;
    this.show(0);

    const last = this.flow.lastElementChild;
    const rects = last ? this.lineRects(last) : [];
    const pages = rects.length ? this.pageOf(rects[rects.length - 1]) + 1 : 1;
    this.spreads = Math.max(1, Math.ceil(pages / this.cols));
  }


  show(spread) {
    this.spread = spread;
    this.flow.style.transform = `translateX(${-spread * this.W}px)`;
  }


  lineRects(p) {
    this.range.selectNodeContents(p);
    return this.range.getClientRects();
  }


  charRect(p, k) {
    const node = p.firstChild;
    if (!node || !node.length) return this.lineRects(p)[0];
    k = Math.max(0, Math.min(k, node.length - 1));
    this.range.setStart(node, k);
    this.range.setEnd(node, k + 1);
    return this.range.getClientRects()[0] || this.range.getBoundingClientRect();
  }


  // 화면 좌표의 사각형이 묶음의 몇 번째 쪽(단)에 있는지
  pageOf(rect, flowLeft = this.flow.getBoundingClientRect().left) {
    if (!rect) return 0;
    return Math.max(0, Math.floor((rect.left - flowLeft + 2) / this.pageW));
  }


  // 구간의 k번째 문단 요소가 원본 어디서 시작하는지 (첫 문단은 잘려 있을 수 있다)
  elStart(k) {
    return Math.max(this.starts[this.lo + k], this.winStart);
  }


  // 쪽의 첫 글자. 문단 → 문단 안 글자 순으로 이진 탐색한다
  firstPositionOfPage(page) {
    const kids = this.flow.children;
    if (!kids.length) return this.winStart;

    const left = this.flow.getBoundingClientRect().left;
    const lastPage = p => {
      const rects = this.lineRects(p);
      return this.pageOf(rects[rects.length - 1], left);
    };

    let lo = 0;
    let hi = kids.length - 1;
    if (lastPage(kids[hi]) < page) return this.elStart(hi);

    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (lastPage(kids[mid]) >= page) hi = mid;
      else lo = mid + 1;
    }

    const p = kids[lo];
    const start = this.elStart(lo);
    if (this.pageOf(this.lineRects(p)[0], left) >= page) return start;

    // 문단이 쪽 경계에 걸쳐 있다 — 새 쪽에 놓인 첫 글자를 찾는다
    let a = 0;
    let b = p.firstChild.length - 1;
    while (a < b) {
      const mid = (a + b) >> 1;
      if (this.pageOf(this.charRect(p, mid), left) >= page) b = mid;
      else a = mid + 1;
    }
    return Math.min(start + a, this.paraEnd(this.lo + lo), this.winEnd);
  }


  // =========================================================
  // 바깥에서 쓰는 인터페이스 (Reader와 같다)
  // =========================================================

  jumpTo(position) {
    if (!this.starts.length) return;
    this.dropFlip();

    // 폴드를 접고 펴는 도중이나 앱이 막 다시 열릴 때는 화면 크기가 0일 수 있다.
    // 이때 그냥 넘어가면 배치가 비어 넘기기가 책 맨 앞부터 시작되고 그 위치가
    // 저장된다. 크기가 잡힐 때까지 기다렸다가 그 위치로 간다.
    if (!this.layout()) {
      this.pending = position;
      this.waitForLayout();
      return;
    }
    this.pending = null;

    // 그 글자에서 시작하는 구간을 배치 → 첫 펼침면이 정확히 그 글자로 시작한다
    position = Math.max(0, Math.min(position, this.text.length));
    if (position >= this.text.length) position = this.prevBound(this.text.length);
    else this.anchor(position);
    this.renderWindow(position, this.nextBound(position));
  }


  // 검색 결과 [position, position + length)가 보이는 펼침면으로 가서 강조한다.
  // 결과 글자에서 바로 쪽을 시작하면 문장 중간부터 읽게 되므로 그 문장 첫머리에서 시작한다.
  reveal(position, length) {
    const para = this.starts[this.indexOf(position)];
    const head = this.text.slice(Math.max(para, position - 200), position);
    const cut = Math.max(...[".", "!", "?", "。", "！", "？"].map(ch => head.lastIndexOf(ch)));
    let start = cut >= 0
      ? position - head.length + cut + 1
      : position - para <= 200 ? para : position;
    while (start < position && /\s/.test(this.text[start])) start++;

    this.jumpTo(start);
    if (!this.ready) return;

    const k = this.indexOf(position) - this.lo;
    const el = this.flow.children[k];
    const from = position - this.elStart(k);
    const range = markSearch(el?.firstChild, from, from + length);
    if (!range) return;

    // 문단이 길면 결과가 다음 펼침면에 있을 수 있다
    const spread = Math.floor(this.pageOf(range.getClientRects()[0]) / this.cols);
    if (spread !== this.spread && spread < this.spreads) this.show(spread);
  }


  waitForLayout() {
    if (this.layoutWait) return;
    const tick = () => {
      this.layoutWait = 0;
      if (this.pending == null) return;
      if (this.viewport.clientWidth && this.viewport.clientHeight) this.jumpTo(this.pending);
      else this.layoutWait = requestAnimationFrame(tick);
    };
    this.layoutWait = requestAnimationFrame(tick);
  }


  // 위치를 잡기 전이면 가려던 위치를 돌려준다 (진행률 표시용 — 저장은 app이 ready로 막는다)
  topPosition() {
    if (!this.ready) return this.pending ?? 0;
    return this.firstPositionOfPage(this.spread * this.cols);
  }


  relayout(fn) {
    const position = this.topPosition();
    fn();
    this.jumpTo(position);
  }


  destroy() {
    clearSearchMark();
    this.dropFlip();
    clearTimeout(this.resizeTimer);
    cancelAnimationFrame(this.layoutWait);
    this.pending = null;
    for (const [type, fn] of Object.entries(this.handlers)) this.viewport.removeEventListener(type, fn);
    window.removeEventListener("keydown", this.onKey);
    window.removeEventListener("resize", this.onResize);
    this.root.replaceChildren();
    this.root.classList.remove("two");
  }


  // =========================================================
  // 넘기기
  // =========================================================

  // 구간 밖으로 나가면 앞 · 뒤 구간을 배치한다 (spread -1 = 그 구간의 마지막 펼침면)
  targetOf(dir) {
    if (!this.ready) return null;
    const { winStart: a, winEnd: b } = this;
    const spread = this.spread + dir;
    if (spread < 0) return a > 0 ? { a: this.prevBound(a), b: a, spread: -1 } : null;
    if (spread >= this.spreads) return b < this.text.length ? { a: b, b: this.nextBound(b), spread: 0 } : null;
    return { a, b, spread };
  }


  moveTo(target) {
    if (target.a !== this.winStart || target.b !== this.winEnd) this.renderWindow(target.a, target.b);
    this.show(target.spread < 0 ? this.spreads - 1 : target.spread);
  }


  notify() {
    this.onUserScroll(this.topPosition());
  }


  go(dir) {
    if (this.flip) {
      if (!this.flip.animating) return; // 손가락으로 넘기는 중
      this.endFlip(this.flip.commit);
    }

    if (reducedMotion.matches) {
      const target = this.targetOf(dir);
      if (!target) return;
      this.moveTo(target);
      this.notify();
      return;
    }

    if (this.beginFlip(dir)) this.finishFlip(true);
  }


  // 쪽 하나를 그린 복제본 (slot 위치). page가 null이면 빈 종이
  face(page, slot) {
    const el = document.createElement("div");
    el.className = "pager-face";
    el.style.left = `${slot * this.pageW}px`;
    el.style.width = `${this.pageW}px`;
    if (page != null) {
      const copy = this.flow.cloneNode(true);
      copy.style.transform = `translateX(${-page * this.pageW}px)`;
      el.appendChild(copy);
    }
    return el;
  }


  // 넘기는 종이 한 장의 배치.
  // sx = 그 쪽의 왼쪽 끝, xs = 책등 x, tx = 다 넘어간 뒤 그 장이 놓일 쪽의 왼쪽 끝.
  // reverse = 이미 넘어가 있던 장을 덮어 오는 경우 (한 쪽 보기에서 앞 쪽으로 갈 때)
  beginFlip(dir, grabY = null) {
    const target = this.targetOf(dir);
    if (!target) return false;

    const from = { a: this.winStart, b: this.winEnd, spread: this.spread };
    const first = this.spread * this.cols;
    const w = this.pageW;
    const h = this.H;
    let under = null;
    let front;
    let back;
    let cfg;

    if (this.cols === 2) {
      if (dir > 0) {
        under = this.face(first, 0);              // 왼쪽 쪽은 넘기는 동안 그대로
        front = this.face(first + 1, 1);          // 넘어가는 오른쪽 쪽
        this.moveTo(target);
        back = this.face(this.spread * 2, 0);     // 그 장의 뒷면 = 새 왼쪽 쪽
        cfg = { sx: w, xs: w, tx: 0, reverse: false };
      } else {
        under = this.face(first + 1, 1);
        front = this.face(first, 0);
        this.moveTo(target);
        back = this.face(this.spread * 2 + 1, 0);
        cfg = { sx: 0, xs: w, tx: w, reverse: false };
      }
    } else if (dir > 0) {
      front = this.face(first, 0);
      this.moveTo(target);
      back = this.face(null, 0);
      cfg = { sx: 0, xs: 0, tx: -w, reverse: false };
    } else {
      under = this.face(first, 0);                // 새 쪽이 덮을 때까지 지금 쪽을 보여 준다
      this.moveTo(target);
      front = this.face(this.spread, 0);
      back = this.face(null, 0);
      cfg = { sx: 0, xs: 0, tx: -w, reverse: true };
    }

    // 잡은 모서리: 위쪽 절반을 잡으면 위 모서리, 아니면 아래 모서리
    const cy = grabY != null && grabY < h / 2 ? 0 : h;
    const outer = cfg.xs === cfg.sx ? cfg.sx + w : cfg.sx;
    const C = { x: outer, y: cy };                  // 평평할 때 모서리
    const C2 = { x: 2 * cfg.xs - outer, y: cy };    // 다 넘어갔을 때 모서리

    back.classList.add("pager-curl-back");
    const flap = document.createElement("div");
    flap.className = "pager-curl-flap";
    flap.appendChild(back);

    const revealShade = this.shade();
    const flapShade = this.shade();

    this.fx.replaceChildren(...[under, revealShade, front, flap, flapShade].filter(Boolean));
    this.flip = {
      dir, from, cfg, w, h, C, C2,
      spineNear: { x: cfg.xs, y: cy },
      spineFar: { x: cfg.xs, y: h - cy },
      front, back, flap, revealShade, flapShade,
      P: cfg.reverse ? C2 : C,
      animating: false, commit: true, raf: 0,
    };
    this.render(this.flip.P);
    return true;
  }


  shade() {
    const el = document.createElement("div");
    el.className = "pager-curl-shade";
    return el;
  }


  // 종이가 책등에서 떨어지지 않게 모서리가 갈 수 있는 곳을 제한한다
  constrain(P) {
    const f = this.flip;
    let { x, y } = P;

    // 바깥쪽으로는 당길 수 없다
    if (f.C.x > f.cfg.xs) x = Math.min(x, f.C.x);
    else x = Math.max(x, f.C.x);

    // 같은 쪽 책등 끝에서 쪽 너비, 반대쪽 책등 끝에서 대각선 길이까지만
    for (const [pivot, radius] of [[f.spineNear, f.w], [f.spineFar, Math.hypot(f.w, f.h)]]) {
      const d = Math.hypot(x - pivot.x, y - pivot.y);
      if (d > radius) {
        x = pivot.x + ((x - pivot.x) * radius) / d;
        y = pivot.y + ((y - pivot.y) * radius) / d;
      }
    }
    return { x, y };
  }


  // 넘어간 정도 (0 = 평평, 1 = 다 넘어감)
  turned() {
    const f = this.flip;
    return Math.max(0, Math.min(1, (f.C.x - f.P.x) / (f.C.x - f.C2.x)));
  }


  // 모서리를 P로 접는다. 접힘선 = 모서리와 P를 잇는 선분의 수직이등분선.
  // 접힘선 바깥(모서리 쪽)은 접힘선에 대칭으로 뒤집혀 뒷면이 보이고,
  // 그 자리에는 아래 쪽이 드러난다.
  render(target) {
    const f = this.flip;
    const P = this.constrain(target);
    f.P = P;

    const { C, w, h, cfg } = f;
    const dx = P.x - C.x;
    const dy = P.y - C.y;
    const len = Math.hypot(dx, dy);

    if (len < 0.5) {
      f.front.style.clipPath = "";
      for (const el of [f.flap, f.revealShade, f.flapShade]) el.style.visibility = "hidden";
      return;
    }
    for (const el of [f.flap, f.revealShade, f.flapShade]) el.style.visibility = "";

    const n = { x: dx / len, y: dy / len };
    const m = { x: (P.x + C.x) / 2, y: (P.y + C.y) / 2 };
    const sheet = [
      { x: cfg.sx, y: 0 }, { x: cfg.sx + w, y: 0 },
      { x: cfg.sx + w, y: h }, { x: cfg.sx, y: h },
    ];
    const stay = clipHalfPlane(sheet, m, n, 1);   // 책등 쪽 — 붙어 있는 부분
    const lifted = clipHalfPlane(sheet, m, n, -1); // 들려서 넘어가는 부분 (종이 위 좌표)

    // 접힘선에 대한 대칭: q' = A q + k n
    const a11 = 1 - 2 * n.x * n.x;
    const a12 = -2 * n.x * n.y;
    const a22 = 1 - 2 * n.y * n.y;
    const k = 2 * (m.x * n.x + m.y * n.y);
    const reflect = q => ({ x: a11 * q.x + a12 * q.y + k * n.x, y: a12 * q.x + a22 * q.y + k * n.y });

    f.front.style.clipPath = polygon(stay, -cfg.sx);

    // 뒷면 요소의 (u, y)는 다 넘어갔을 때 쪽 좌표 → 종이 위 점 (K - u, y) → 접힘선 대칭
    const K = 2 * cfg.xs - cfg.tx;
    f.back.style.transform =
      `matrix(${-a11},${-a12},${a12},${a22},${a11 * K + k * n.x},${a12 * K + k * n.y})`;
    f.back.style.clipPath = polygon(lifted.map(q => ({ x: K - q.x, y: q.y })), 0);

    // 접힌 날개: 접힘선 쪽이 어둡고 가운데가 살짝 밝아 휘어진 종이처럼 보인다
    this.paintShade(f.flapShade, lifted.map(reflect), m, n, [
      [0, "rgb(0 0 0 / 0.30)"],
      [0.10 * w, "rgb(0 0 0 / 0.08)"],
      [0.32 * w, "rgb(255 255 255 / 0.07)"],
      [0.9 * w, "rgb(0 0 0 / 0.12)"],
    ]);

    // 드러난 아래 쪽: 접힘선 가까이 들린 종이의 그림자
    this.paintShade(f.revealShade, lifted, m, { x: -n.x, y: -n.y }, [
      [0, "rgb(0 0 0 / 0.40)"],
      [0.06 * w, "rgb(0 0 0 / 0.18)"],
      [0.25 * w, "rgb(0 0 0 / 0)"],
    ]);
  }


  // fx 전체 크기 요소에 접힘선에서 dir 방향으로 번지는 그러데이션을 칠하고 영역으로 자른다
  paintShade(el, area, m, dir, stops) {
    el.style.clipPath = polygon(area, 0);

    const W = this.fx.clientWidth || this.W;
    const H = this.fx.clientHeight || this.H;
    const angle = Math.atan2(dir.x, -dir.y);
    const L = Math.abs(W * Math.sin(angle)) + Math.abs(H * Math.cos(angle));
    const start = { x: W / 2 - (dir.x * L) / 2, y: H / 2 - (dir.y * L) / 2 };
    const s0 = (m.x - start.x) * dir.x + (m.y - start.y) * dir.y;

    const list = stops.map(([d, color]) => `${color} ${(s0 + d).toFixed(1)}px`).join(", ");
    el.style.background = `linear-gradient(${((angle * 180) / Math.PI).toFixed(2)}deg, ${list})`;
  }


  // 넘김을 마저 하거나(commit) 되돌린다. 모서리가 살짝 들리며 호를 그리게 움직인다
  finishFlip(commit) {
    const f = this.flip;
    f.animating = true;
    f.commit = commit;

    const end = commit !== f.cfg.reverse ? f.C2 : f.C;
    const P0 = { ...f.P };
    const dist = Math.hypot(end.x - P0.x, end.y - P0.y);
    const share = Math.min(1, dist / (2 * f.w));
    const duration = FLIP_MS * Math.sqrt(share) + 60;
    const lift = (f.C.y === 0 ? 1 : -1) * f.h * 0.14 * share;
    const fromRest = Math.hypot(P0.x - f.C.x, P0.y - f.C.y) < 1 || Math.hypot(P0.x - f.C2.x, P0.y - f.C2.y) < 1;
    const start = performance.now();

    const step = now => {
      if (this.flip !== f) return;
      const t = Math.min(1, (now - start) / duration);
      // 처음부터 넘기면 천천히 들었다가 가속, 손을 뗀 뒤면 바로 감속
      const e = fromRest ? (t < 0.5 ? 2 * t * t : 1 - Math.pow(-2 * t + 2, 2) / 2) : 1 - Math.pow(1 - t, 3);
      this.render({
        x: P0.x + (end.x - P0.x) * e,
        y: P0.y + (end.y - P0.y) * e + lift * Math.sin(Math.PI * e),
      });
      if (t < 1) f.raf = requestAnimationFrame(step);
      else this.endFlip(commit);
    };
    f.raf = requestAnimationFrame(step);
  }


  endFlip(commit) {
    const f = this.flip;
    if (!f) return;
    cancelAnimationFrame(f.raf);
    this.flip = null;
    this.fx.replaceChildren();

    if (commit) {
      this.notify();
    } else {
      this.moveTo(f.from);
    }
  }


  // 위치를 바깥에서 정할 때 — 넘기던 장만 치운다
  dropFlip() {
    if (!this.flip) return;
    cancelAnimationFrame(this.flip.raf);
    this.flip = null;
    this.fx.replaceChildren();
  }


  // =========================================================
  // 입력
  // =========================================================

  onPointerDown(e) {
    if (e.button > 0) return;
    if (this.flip) {
      if (!this.flip.animating) return;
      this.endFlip(this.flip.commit);
    }

    const now = performance.now();
    this.drag = { id: e.pointerId, x: e.clientX, y: e.clientY, t: now, lastX: e.clientX, lastT: now, v: 0, started: false, dead: false, dir: 0 };
    try { this.viewport.setPointerCapture(e.pointerId); } catch {}
  }


  onPointerMove(e) {
    const d = this.drag;
    if (!d || e.pointerId !== d.id) return;

    const dx = e.clientX - d.x;
    const dy = e.clientY - d.y;

    if (!d.started) {
      if (Math.abs(dx) < DRAG_START_PX || Math.abs(dx) < Math.abs(dy)) return;
      d.started = true;
      d.dir = dx < 0 ? 1 : -1;
      const grabY = d.y - this.viewport.getBoundingClientRect().top;
      d.dead = reducedMotion.matches || !this.beginFlip(d.dir, grabY);
    }

    const now = performance.now();
    d.v = (e.clientX - d.lastX) / Math.max(1, now - d.lastT);
    d.lastX = e.clientX;
    d.lastT = now;

    if (d.dead) return;

    // 손가락이 움직인 만큼 모서리가 따라온다 (쪽 끝까지 당기지 않아도 넘어가게 조금 증폭)
    const f = this.flip;
    const rest = f.cfg.reverse ? f.C2 : f.C;
    const gain = (2 * this.pageW) / (this.cols === 2 ? this.pageW * 1.3 : this.W * 0.95);
    this.render({ x: rest.x + dx * gain, y: rest.y + dy });
  }


  onPointerUp(e) {
    const d = this.drag;
    if (!d || e.pointerId !== d.id) return;
    this.drag = null;

    if (!d.started) {
      if (performance.now() - d.t < 500) this.tap(e.clientX);
      return;
    }

    if (d.dead) {
      // 애니메이션 끔 — 스와이프 방향으로 바로 넘긴다
      if (reducedMotion.matches) {
        const target = this.targetOf(d.dir);
        if (target) {
          this.moveTo(target);
          this.notify();
        }
      }
      return;
    }

    const progress = this.flip.cfg.reverse ? 1 - this.turned() : this.turned();
    const forward = d.dir > 0 ? -d.v : d.v; // 넘기는 방향의 속도
    const commit = forward > -FLICK_PX_PER_MS && (forward > FLICK_PX_PER_MS || progress > 0.3);
    this.finishFlip(commit);
  }


  onPointerCancel(e) {
    const d = this.drag;
    if (!d || e.pointerId !== d.id) return;
    this.drag = null;
    if (d.started && !d.dead && this.flip) this.finishFlip(false);
  }


  // 왼쪽 가장자리 = 앞 쪽, 오른쪽 가장자리 = 다음 쪽, 가운데 = 메뉴
  tap(x) {
    const r = this.viewport.getBoundingClientRect();
    const rel = (x - r.left) / r.width;
    if (rel < 0.3) this.go(-1);
    else if (rel > 0.7) this.go(1);
    else this.onTap();
  }


  onKey(e) {
    if (e.target instanceof HTMLInputElement) return;
    if (["ArrowRight", "PageDown", " "].includes(e.key)) this.go(1);
    else if (["ArrowLeft", "PageUp"].includes(e.key)) this.go(-1);
    else return;
    e.preventDefault();
  }


  // 폴드를 접고 펼치면 화면 크기가 바뀐다 → 같은 글자에서 다시 배치
  onResize() {
    clearTimeout(this.resizeTimer);
    this.resizeTimer = setTimeout(() => {
      if (!this.ready) {
        if (this.pending != null) this.jumpTo(this.pending);
        return;
      }
      if (this.flip) this.endFlip(this.flip.commit);
      this.relayout(() => {});
    }, 150);
  }
}


// 볼록 다각형을 반평면 (q - m)·n * side >= 0 으로 자른다 (Sutherland–Hodgman)
function clipHalfPlane(points, m, n, side) {
  const inside = q => ((q.x - m.x) * n.x + (q.y - m.y) * n.y) * side >= 0;
  const out = [];

  for (let i = 0; i < points.length; i++) {
    const a = points[i];
    const b = points[(i + 1) % points.length];
    const ina = inside(a);
    const inb = inside(b);
    if (ina) out.push(a);
    if (ina !== inb) {
      const da = (a.x - m.x) * n.x + (a.y - m.y) * n.y;
      const db = (b.x - m.x) * n.x + (b.y - m.y) * n.y;
      const t = da / (da - db);
      out.push({ x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t });
    }
  }
  return out;
}


function polygon(points, dx) {
  if (points.length < 3) return "polygon(0 0, 0 0, 0 0)";
  return `polygon(${points.map(q => `${(q.x + dx).toFixed(1)}px ${q.y.toFixed(1)}px`).join(", ")})`;
}
