// 본문 렌더링 + 위치 추적 (가상 스크롤)
//
// 127만 자 소설을 통째로 DOM에 넣으면 문단 노드가 3만 개 가까이 되어 폰에서 버겁다.
// 현재 위치 주변 문단만 DOM에 두고, 끝에 가까워지면 늘리고 반대쪽은 잘라낸다.
//
// 위치 정의는 PC의 GetTopVisiblePosition()과 같다 — "화면 맨 위 글자"의 원본 문자열 인덱스.
// PC는 줄 단위라 문단 중간을 가리킬 수 있으므로, 문단 안에서는 높이 비율로 환산한다.

const CHUNK = 150;      // 한 번에 늘리는 문단 수
const MAX_RENDERED = 600;
const EDGE_PX = 2000;   // 이만큼 남으면 미리 늘린다
const REVEAL_AT = 0.3;  // 검색 결과를 화면 위에서 이만큼 내려온 곳에 둔다


// 검색 결과 강조 — CSS Custom Highlight API. DOM을 건드리지 않으므로 위치 계산에 영향이 없다.
// 지원하지 않는 브라우저에서는 강조 없이 이동만 한다.
export function markSearch(node, start, end) {
  if (!globalThis.CSS?.highlights || typeof Highlight === "undefined" || !node) return null;
  const range = document.createRange();
  range.setStart(node, Math.max(0, Math.min(start, node.length)));
  range.setEnd(node, Math.max(0, Math.min(end, node.length)));
  CSS.highlights.set("bv-search", new Highlight(range));
  return range;
}


export function clearSearchMark() {
  globalThis.CSS?.highlights?.delete("bv-search");
}


// 본문과 문단 인덱스 — 스크롤 모드(Reader)와 책 모드(PagedReader)가 함께 쓴다
export class TextBase {
  constructor() {
    this.text = "";
    this.starts = [];
  }


  setText(text) {
    this.text = text;

    // 문단 = \n으로 나눈 조각. start는 원본 인덱스 (\r은 그대로 둔 채 센다)
    const starts = [0];
    let i = text.indexOf("\n");
    while (i >= 0) {
      starts.push(i + 1);
      i = text.indexOf("\n", i + 1);
    }
    this.starts = starts;
  }


  get length() {
    return this.text.length;
  }


  paraEnd(i) {
    return i + 1 < this.starts.length ? this.starts[i + 1] - 1 : this.text.length;
  }


  paraText(i) {
    let t = this.text.slice(this.starts[i], this.paraEnd(i));
    // 표시용으로만 \r을 뗀다. 인덱스는 starts가 들고 있으므로 영향 없다
    if (t.endsWith("\r")) t = t.slice(0, -1);
    return t;
  }


  makeEl(i) {
    const p = document.createElement("p");
    p.dataset.i = i;
    p.textContent = this.paraText(i) || "​"; // 빈 줄도 높이를 갖게
    return p;
  }


  // 위치를 품은 문단 = start <= position인 마지막 문단
  indexOf(position) {
    let lo = 0;
    let hi = this.starts.length - 1;
    while (lo < hi) {
      const mid = (lo + hi + 1) >> 1;
      if (this.starts[mid] <= position) lo = mid;
      else hi = mid - 1;
    }
    return lo;
  }


  // 위치에서 시작하는 첫 문장 (PC의 GetFirstVisibleSentence와 같은 규칙)
  sentenceAt(position) {
    const rest = this.text.slice(position, position + 400);
    let end = -1;
    for (const ch of [".", "!", "?", "。", "！", "？"]) {
      const k = rest.indexOf(ch);
      if (k >= 0 && (end < 0 || k < end)) end = k;
    }
    let s = end >= 0 ? rest.slice(0, end + 1) : rest.slice(0, 60);
    s = s.replace(/[\r\n]/g, " ").trim();
    if (s.length > 50) s = s.slice(0, 50) + "...";
    return s || "현재 위치";
  }
}


export class Reader extends TextBase {
  constructor(scroller, content, onUserScroll) {
    super();
    this.scroller = scroller;
    this.content = content;
    this.onUserScroll = onUserScroll;
    this.lo = 0;
    this.hi = 0;
    this.suppress = 0;

    this.handleScroll = this.handleScroll.bind(this);
    scroller.addEventListener("scroll", this.handleScroll, { passive: true });
  }


  get ready() {
    return this.content.children.length > 0;
  }


  render(lo, hi) {
    const frag = document.createDocumentFragment();
    for (let i = lo; i < hi; i++) frag.appendChild(this.makeEl(i));
    this.content.replaceChildren(frag);
    this.lo = lo;
    this.hi = hi;
  }


  // 프로그램이 일으킨 스크롤은 "사용자가 읽었다"로 치지 않는다
  quietly(fn) {
    this.suppress++;
    fn();
    requestAnimationFrame(() => requestAnimationFrame(() => this.suppress--));
  }


  jumpTo(position) {
    if (!this.starts.length) return;

    position = Math.max(0, Math.min(position, this.text.length));

    const i = this.indexOf(position);
    this.render(Math.max(0, i - CHUNK), Math.min(this.starts.length, i + CHUNK * 2));

    const el = this.content.children[i - this.lo];
    const len = this.paraEnd(i) - this.starts[i];
    const frac = len > 0 ? (position - this.starts[i]) / len : 0;

    this.quietly(() => {
      this.scroller.scrollTop = el.offsetTop + frac * el.offsetHeight;
    });
  }


  // 검색 결과 [position, position + length)를 화면 위쪽 1/3쯤에 보이고 강조한다
  reveal(position, length) {
    this.jumpTo(position);

    const i = this.indexOf(position);
    const el = this.content.children[i - this.lo];
    const start = position - this.starts[i];
    const range = markSearch(el?.firstChild, start, start + length);
    if (!range) return;

    const rect = range.getBoundingClientRect();
    const box = this.scroller.getBoundingClientRect();
    this.quietly(() => {
      this.scroller.scrollTop += rect.top - box.top - this.scroller.clientHeight * REVEAL_AT;
    });
  }


  // 화면 맨 위 글자의 인덱스
  topPosition() {
    const children = this.content.children;
    if (!children.length) return 0;

    const top = this.scroller.scrollTop;

    // offsetTop은 단조 증가 → 아래쪽 경계가 top을 넘는 첫 문단을 이진 탐색
    let lo = 0;
    let hi = children.length - 1;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      const el = children[mid];
      if (el.offsetTop + el.offsetHeight > top) hi = mid;
      else lo = mid + 1;
    }

    const el = children[lo];
    const i = this.lo + lo;
    const len = this.paraEnd(i) - this.starts[i];
    const frac = Math.max(0, Math.min(1, (top - el.offsetTop) / (el.offsetHeight || 1)));

    return this.starts[i] + Math.floor(frac * len);
  }


  handleScroll() {
    this.extend();

    if (this.suppress === 0) this.onUserScroll(this.topPosition());
  }


  extend() {
    const s = this.scroller;

    if (s.scrollTop < EDGE_PX && this.lo > 0) {
      this.prepend();
    } else if (s.scrollHeight - s.scrollTop - s.clientHeight < EDGE_PX && this.hi < this.starts.length) {
      this.append();
    }
  }


  // 위에 붙이면 기존 글이 아래로 밀리므로 그만큼 scrollTop을 보정한다.
  // (Safari는 overflow-anchor를 지원하지 않아 직접 한다)
  prepend() {
    const anchor = this.content.firstElementChild;
    const before = anchor.offsetTop;

    const newLo = Math.max(0, this.lo - CHUNK);
    const frag = document.createDocumentFragment();
    for (let i = newLo; i < this.lo; i++) frag.appendChild(this.makeEl(i));

    this.quietly(() => {
      this.content.prepend(frag);
      this.scroller.scrollTop += anchor.offsetTop - before;
    });
    this.lo = newLo;

    // 아래쪽 잘라내기 — 보이는 곳보다 아래라 보정 불필요
    while (this.hi - this.lo > MAX_RENDERED) {
      this.content.lastElementChild.remove();
      this.hi--;
    }
  }


  append() {
    const newHi = Math.min(this.starts.length, this.hi + CHUNK);
    const frag = document.createDocumentFragment();
    for (let i = this.hi; i < newHi; i++) frag.appendChild(this.makeEl(i));
    this.content.appendChild(frag);
    this.hi = newHi;

    // 위쪽 잘라내기 — 글이 위로 당겨지므로 보정
    const excess = this.hi - this.lo - MAX_RENDERED;
    if (excess > 0) {
      const anchor = this.content.children[excess];
      const before = anchor.offsetTop;
      this.quietly(() => {
        for (let k = 0; k < excess; k++) this.content.firstElementChild.remove();
        this.scroller.scrollTop -= before - anchor.offsetTop;
      });
      this.lo += excess;
    }
  }


  // 글꼴 크기 등을 바꿀 때 — 보던 글자를 지키며 다시 배치
  relayout(fn) {
    const position = this.topPosition();
    fn();
    this.jumpTo(position);
  }


  destroy() {
    clearSearchMark();
    this.scroller.removeEventListener("scroll", this.handleScroll);
    this.content.replaceChildren();
  }
}
