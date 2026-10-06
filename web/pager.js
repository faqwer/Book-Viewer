// 책 모드 — 쪽 단위로 넘기며 읽기. 넓은 화면(폴드를 펼친 화면 등)은 두 쪽 펼침.
//
// 위치 정의는 스크롤 모드와 같은 원본 문자열 인덱스이고,
// 책 모드에서는 "지금 펼침면의 첫 글자"를 위치로 쓴다.
//
// 배치: 높이가 고정된 상자에 CSS 다단(column)으로 글을 흘리면 넘치는 글이 오른쪽에
// 단을 계속 만든다. 한 단 = 한 쪽이고, 상자를 펼침면 너비만큼 왼쪽으로 밀어 넘긴다.
// 책 전체를 한 번에 흘리면 폰이 버티지 못하므로 약 2만 자씩 "묶음"으로 나눠
// 지금 묶음만 배치한다. 묶음 경계는 되도록 빈 줄(장면 전환)에서 끊고,
// 묶음 마지막 쪽은 덜 찰 수 있다 (장 끝처럼).
//
// 책장 넘김: 넘기기 전 쪽들을 복제해 위에 덮어 두고, 실제 본문은 곧바로 다음
// 펼침면으로 옮긴다. 그 위에서 한 장(앞면 = 넘어가는 쪽, 뒷면 = 새로 나타나는 쪽)이
// 책등을 축으로 3D 회전한다. 손가락을 따라 움직이다가 놓으면 마저 넘기거나 되돌린다.

import { TextBase } from "./reader.js";

const BLOCK_CHARS = 20000;
const TWO_PAGE_MIN_WIDTH = 600;
const DRAG_START_PX = 12;
const FLICK_PX_PER_MS = 0.4;
const FLIP_MS = 480;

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

    this.blocks = [0];  // 묶음 시작 문단 인덱스. 마지막 값은 문단 수
    this.block = -1;
    this.lo = 0;        // 지금 묶음의 첫 문단
    this.spread = 0;    // 묶음 안에서 몇 번째 펼침면인지
    this.spreads = 1;
    this.flip = null;
    this.drag = null;
    this.resizeTimer = 0;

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
    this.blocks = this.splitBlocks();
    this.block = -1;
  }


  splitBlocks() {
    const n = this.starts.length;
    const blocks = [0];
    let begin = 0;

    for (let i = 0; i < n - 1; i++) {
      const size = this.paraEnd(i) - this.starts[begin];
      if (size < BLOCK_CHARS) continue;

      const blank = this.paraEnd(i) - this.starts[i] <= 1; // 빈 줄 (\r만 남은 줄 포함)
      if (blank || size >= BLOCK_CHARS * 1.5) {
        blocks.push(i + 1);
        begin = i + 1;
      }
    }

    blocks.push(n);
    return blocks;
  }


  blockOf(i) {
    let lo = 0;
    let hi = this.blocks.length - 2;
    while (lo < hi) {
      const mid = (lo + hi + 1) >> 1;
      if (this.blocks[mid] <= i) lo = mid;
      else hi = mid - 1;
    }
    return lo;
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


  renderBlock(b) {
    const frag = document.createDocumentFragment();
    for (let i = this.blocks[b]; i < this.blocks[b + 1]; i++) frag.appendChild(this.makeEl(i));
    this.flow.replaceChildren(frag);
    this.block = b;
    this.lo = this.blocks[b];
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


  pageOfPosition(position) {
    const i = this.indexOf(position);
    const p = this.flow.children[i - this.lo];
    if (!p) return 0;
    const offset = position - this.starts[i];
    return this.pageOf(offset > 0 ? this.charRect(p, offset) : this.lineRects(p)[0]);
  }


  // 쪽의 첫 글자. 문단 → 문단 안 글자 순으로 이진 탐색한다
  firstPositionOfPage(page) {
    const kids = this.flow.children;
    if (!kids.length) return this.starts[this.lo] ?? 0;

    const left = this.flow.getBoundingClientRect().left;
    const lastPage = p => {
      const rects = this.lineRects(p);
      return this.pageOf(rects[rects.length - 1], left);
    };

    let lo = 0;
    let hi = kids.length - 1;
    if (lastPage(kids[hi]) < page) return this.starts[this.lo + hi];

    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (lastPage(kids[mid]) >= page) hi = mid;
      else lo = mid + 1;
    }

    const p = kids[lo];
    const i = this.lo + lo;
    if (this.pageOf(this.lineRects(p)[0], left) >= page) return this.starts[i];

    // 문단이 쪽 경계에 걸쳐 있다 — 새 쪽에 놓인 첫 글자를 찾는다
    let a = 0;
    let b = p.firstChild.length - 1;
    while (a < b) {
      const mid = (a + b) >> 1;
      if (this.pageOf(this.charRect(p, mid), left) >= page) b = mid;
      else a = mid + 1;
    }
    return Math.min(this.starts[i] + a, this.paraEnd(i));
  }


  // =========================================================
  // 바깥에서 쓰는 인터페이스 (Reader와 같다)
  // =========================================================

  jumpTo(position) {
    if (!this.starts.length) return;
    this.dropFlip();
    if (!this.layout()) return;

    position = Math.max(0, Math.min(position, this.text.length));
    this.renderBlock(this.blockOf(this.indexOf(position)));

    const spread = Math.floor(this.pageOfPosition(position) / this.cols);
    this.show(Math.min(spread, this.spreads - 1));
  }


  topPosition() {
    if (this.block < 0) return 0;
    return this.firstPositionOfPage(this.spread * this.cols);
  }


  relayout(fn) {
    const position = this.topPosition();
    fn();
    this.jumpTo(position);
  }


  destroy() {
    this.dropFlip();
    clearTimeout(this.resizeTimer);
    for (const [type, fn] of Object.entries(this.handlers)) this.viewport.removeEventListener(type, fn);
    window.removeEventListener("keydown", this.onKey);
    window.removeEventListener("resize", this.onResize);
    this.root.replaceChildren();
    this.root.classList.remove("two");
  }


  // =========================================================
  // 넘기기
  // =========================================================

  targetOf(dir) {
    const spread = this.spread + dir;
    if (spread < 0) return this.block > 0 ? { block: this.block - 1, spread: -1 } : null;
    if (spread >= this.spreads) return this.block < this.blocks.length - 2 ? { block: this.block + 1, spread: 0 } : null;
    return { block: this.block, spread };
  }


  moveTo(target) {
    if (target.block !== this.block) this.renderBlock(target.block);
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


  // 쪽 하나를 그린 복제본. page가 null이면 빈 종이
  face(page, slot, cls = "") {
    const el = document.createElement("div");
    el.className = `pager-face ${cls}`;
    if (slot != null) {
      el.style.left = `${slot * this.pageW}px`;
      el.style.width = `${this.pageW}px`;
    }
    if (page != null) {
      const copy = this.flow.cloneNode(true);
      copy.style.transform = `translateX(${-page * this.pageW}px)`;
      el.appendChild(copy);
    }
    const shade = document.createElement("div");
    shade.className = "pager-shade";
    el.appendChild(shade);
    return el;
  }


  // 책등 쪽 모서리(hinge)를 축으로 도는 한 장
  leaf(slot, hinge, front, back) {
    const el = document.createElement("div");
    el.className = `pager-leaf hinge-${hinge}`;
    el.style.left = `${slot * this.pageW}px`;
    el.style.width = `${this.pageW}px`;
    front.classList.add("front");
    back.classList.add("back");
    el.append(front, back);
    return el;
  }


  cast(slot) {
    const el = document.createElement("div");
    el.className = "pager-cast";
    el.style.left = `${slot * this.pageW}px`;
    el.style.width = `${this.pageW}px`;
    return el;
  }


  beginFlip(dir) {
    const target = this.targetOf(dir);
    if (!target) return false;

    const from = { block: this.block, spread: this.spread };
    const first = this.spread * this.cols;
    let under = null;
    let leaf;
    let cast;

    if (this.cols === 2) {
      if (dir > 0) {
        under = this.face(first, 0);            // 왼쪽 쪽은 넘기는 동안 그대로
        const front = this.face(first + 1);     // 넘어가는 오른쪽 쪽
        this.moveTo(target);
        const back = this.face(this.spread * 2); // 넘어가 새 왼쪽 쪽이 될 면
        leaf = this.leaf(1, "left", front, back);
        cast = this.cast(1);
      } else {
        under = this.face(first + 1, 1);
        const front = this.face(first);
        this.moveTo(target);
        const back = this.face(this.spread * 2 + 1);
        leaf = this.leaf(0, "right", front, back);
        cast = this.cast(0);
      }
    } else if (dir > 0) {
      const front = this.face(first);
      this.moveTo(target);
      leaf = this.leaf(0, "left", front, this.face(null));
      cast = this.cast(0);
    } else {
      under = this.face(first, 0);              // 새 쪽이 덮을 때까지 지금 쪽을 보여 준다
      this.moveTo(target);
      leaf = this.leaf(0, "left", this.face(this.spread), this.face(null));
      cast = this.cast(0);
    }

    this.fx.replaceChildren(...[under, cast, leaf].filter(Boolean));
    this.flip = { dir, cols: this.cols, from, leaf, cast, p: 0, animating: false, commit: true, raf: 0 };
    this.setProgress(0);
    return true;
  }


  setProgress(p) {
    const f = this.flip;
    f.p = p;

    let angle;
    if (f.cols === 2) angle = f.dir > 0 ? -180 * p : 180 * p;
    else angle = f.dir > 0 ? -180 * p : -180 * (1 - p);

    const lift = Math.sin((Math.abs(angle) * Math.PI) / 180);
    f.leaf.style.transform = `rotateY(${angle}deg)`;
    f.leaf.style.setProperty("--lift", lift.toFixed(3));
    f.cast.style.opacity = (lift * 0.9).toFixed(3);
  }


  finishFlip(commit) {
    const f = this.flip;
    f.animating = true;
    f.commit = commit;

    const from = f.p;
    const to = commit ? 1 : 0;
    const duration = FLIP_MS * Math.abs(to - from) + 60;
    const start = performance.now();

    const step = now => {
      if (this.flip !== f) return;
      const t = Math.min(1, (now - start) / duration);
      const eased = 1 - Math.pow(1 - t, 3);
      this.setProgress(from + (to - from) * eased);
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
      if (f.from.block !== this.block) this.renderBlock(f.from.block);
      this.show(f.from.spread);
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
      d.dead = reducedMotion.matches || !this.beginFlip(d.dir);
    }

    const now = performance.now();
    d.v = (e.clientX - d.lastX) / Math.max(1, now - d.lastT);
    d.lastX = e.clientX;
    d.lastT = now;

    if (d.dead) return;

    const span = this.cols === 2 ? this.pageW * 1.2 : this.W * 0.9;
    const pulled = d.dir > 0 ? -dx : dx;
    this.setProgress(Math.max(0, Math.min(1, pulled / span)));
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

    const forward = d.dir > 0 ? -d.v : d.v; // 넘기는 방향의 속도
    const commit = forward > -FLICK_PX_PER_MS && (forward > FLICK_PX_PER_MS || this.flip.p > 0.3);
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
      if (this.block < 0) return;
      if (this.flip) this.endFlip(this.flip.commit);
      this.relayout(() => {});
    }, 150);
  }
}
