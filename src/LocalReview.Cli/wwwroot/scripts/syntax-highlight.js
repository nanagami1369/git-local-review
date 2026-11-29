// シンタックスハイライト。
//
// highlight.js が返す HTML はそのまま DOM に入れない。DOMParser で読み（スクリプトは動かない）、
// トークンの span のクラスとテキストだけを取り出して、自前の要素に組み直す。
// highlight.js のエスケープに不備があっても、ファイルの中身がタグとして動くことはない。
// highlight.js は vendor のスクリプトがグローバルの hljs として読み込む。

/** highlight.js の別名で引けない拡張子と言語の対応。 */
const LANGUAGE_BY_EXTENSION = {
  csproj: "xml", fsproj: "xml", vbproj: "xml", props: "xml", targets: "xml", slnx: "xml",
  xaml: "xml", axaml: "xml", resx: "xml", config: "xml", nuspec: "xml", manifest: "xml",
  editorconfig: "ini", gitattributes: "ini", gitconfig: "ini",
  psm1: "powershell", psd1: "powershell",
};

/** 拡張子がなく、ファイル名で言語が決まるもの。 */
const LANGUAGE_BY_FILE_NAME = { makefile: "makefile", gnumakefile: "makefile" };

/**
 * 一度にハイライトする文字数の上限（highlight.js が時間を使い切らないように）。49 万文字で 1 秒強かかった。
 * 差分の片側がこれを超えるときは、変更箇所の周りだけを区切ってハイライトし、合計もこの文字数までにする。
 */
const HIGHLIGHT_MAX_LENGTH = 500_000;

/** 区切ってハイライトするときに、変更箇所の前後に含める行数。省略で残す行（前後 3 行）より広くとる。 */
const HIGHLIGHT_REGION_CONTEXT = 20;

/** ハイライト結果のクラスとして受け付けるもの（hljs-keyword や、スコープの続きの class_ など）。 */
const SCOPE_CLASS_PATTERN = /^(hljs-[\w-]+|[a-z][a-z0-9]*_+)$/;

/** 差分の行の左右と、ハイライト結果の変更前・変更後の対応。 */
const SIDE_CELLS = { old: "left", new: "right" };

/** ファイルのパスから highlight.js の言語名を決める。対応する言語がなければ null。 */
function languageOf(path) {
  if (typeof hljs === "undefined") { return null; }
  const fileName = path.slice(path.lastIndexOf("/") + 1).toLowerCase();
  const byName = LANGUAGE_BY_FILE_NAME[fileName];
  const dot = fileName.lastIndexOf(".");
  const extension = dot >= 0 ? fileName.slice(dot + 1) : "";
  const language = byName ?? LANGUAGE_BY_EXTENSION[extension] ?? extension;
  return language && hljs.getLanguage(language) ? language : null;
}

/** ハイライト結果を、差分の結果（/file のレスポンス）ごとに覚えておく。 */
const highlightCache = new WeakMap();

/**
 * 差分の変更前・変更後それぞれの行をハイライトし、{ old: Map(行番号 → DocumentFragment), new: … } を返す。
 * 行を順につないでからハイライトするので、複数行にまたがるコメントや文字列も色が付く。
 * 片側が上限を超える大きなファイルは、変更箇所の周りだけを区切ってハイライトする。区切りの外は色なしで、区切りの中でも、区切りの外から続くコメントや文字列は色がずれることがある。
 * 言語が決まらないファイルは null。
 */
export function highlightView(view) {
  if (highlightCache.has(view)) { return highlightCache.get(view); }
  const language = view.isBinary ? null : languageOf(view.change.path);
  let result = null;
  if (language) {
    result = {};
    const rows = view.rows.filter((row) => !row.isGap);
    const regions = changeRegions(rows);
    for (const [side, cellName] of Object.entries(SIDE_CELLS)) {
      const cells = rows.map((row) => row[cellName]).filter((cell) => cell);
      const length = cells.reduce((sum, cell) => sum + cell.text.length + 1, 0);
      result[side] = length <= HIGHLIGHT_MAX_LENGTH
        ? highlightCells(cells, language)
        : highlightRegions(rows, cellName, regions, language);
    }
  }
  highlightCache.set(view, result);
  return result;
}

/**
 * 変更のある行の前後 HIGHLIGHT_REGION_CONTEXT 行を区切りにし、重なる区切りはつなげる。
 * @param {object[]} rows 差分の行（省略位置を除いたもの）。
 * @returns {{ start: number, end: number }[]} 行の位置の範囲（end は含まない）。上から順。
 */
function changeRegions(rows) {
  const regions = [];
  rows.forEach((row, index) => {
    const isChanged = row.left?.kind !== "Context" || row.right?.kind !== "Context";
    if (!isChanged) { return; }
    const start = Math.max(0, index - HIGHLIGHT_REGION_CONTEXT);
    const end = Math.min(rows.length, index + HIGHLIGHT_REGION_CONTEXT + 1);
    const last = regions.at(-1);
    if (last && start <= last.end) {
      last.end = Math.max(last.end, end);
    } else {
      regions.push({ start, end });
    }
  });
  return regions;
}

/**
 * 区切りごとに片側の行をハイライトする。上の区切りから順に、合計が上限の文字数に届くまで続ける。
 * @param {object[]} rows 差分の行（省略位置を除いたもの）。
 * @param {string} cellName 片側のセルの名前（"left" か "right"）。
 * @param {{ start: number, end: number }[]} regions 区切り。
 * @param {string} language highlight.js の言語名。
 * @returns {Map<number, DocumentFragment>} 行番号からハイライトした行。
 */
function highlightRegions(rows, cellName, regions, language) {
  const lines = new Map();
  let budget = HIGHLIGHT_MAX_LENGTH;
  for (const region of regions) {
    const cells = rows.slice(region.start, region.end).map((row) => row[cellName]).filter((cell) => cell);
    const length = cells.reduce((sum, cell) => sum + cell.text.length + 1, 0);
    if (length > budget) { break; }
    budget -= length;
    for (const [number, fragment] of highlightCells(cells, language)) { lines.set(number, fragment); }
  }
  return lines;
}

/**
 * コードブロックの文字をハイライトした DocumentFragment を返す。言語は highlight.js の名前か別名で、
 * 対応していなければ（ハイライトに失敗したときも）null。
 */
export function highlightCode(text, languageName) {
  if (typeof hljs === "undefined" || !languageName || !hljs.getLanguage(languageName)) { return null; }
  if (text.length > HIGHLIGHT_MAX_LENGTH) { return null; }
  try {
    const fragment = document.createDocumentFragment();
    highlightLines(text, languageName).forEach((line, index) => {
      if (index > 0) { fragment.append("\n"); }
      fragment.append(line);
    });
    return fragment;
  } catch (error) {
    console.warn("シンタックスハイライトに失敗しました", error);
    return null;
  }
}

/** 片側の行をまとめてハイライトする。失敗したら空の Map（色なしで表示する）。 */
function highlightCells(cells, language) {
  const lines = new Map();
  const text = cells.map((cell) => cell.text).join("\n");
  if (cells.length === 0 || text.length > HIGHLIGHT_MAX_LENGTH) { return lines; }
  try {
    const fragments = highlightLines(text, language);
    if (fragments.length !== cells.length) { return lines; }
    cells.forEach((cell, index) => lines.set(cell.number, fragments[index]));
  } catch (error) {
    console.warn("シンタックスハイライトに失敗しました", error);
  }
  return lines;
}

/** テキストをハイライトし、行ごとの DocumentFragment にする。行をまたぐトークンは各行で span を開き直す。 */
function highlightLines(text, language) {
  const html = hljs.highlight(text, { language, ignoreIllegals: true }).value;
  // <pre> の直後の改行1つはパーサーが捨てるので、先頭に1つ足して元の改行を守る。
  const parsed = new DOMParser().parseFromString(`<pre>\n${html}</pre>`, "text/html").querySelector("pre");
  const lines = [];
  const open = [];
  const startLine = () => {
    const root = document.createDocumentFragment();
    let parent = root;
    for (const classes of open) {
      const span = createScopeSpan(classes);
      parent.append(span);
      parent = span;
    }
    return { root, parent };
  };
  let line = startLine();
  const walk = (node) => {
    for (const child of node.childNodes) {
      if (child.nodeType === Node.TEXT_NODE) {
        child.data.split("\n").forEach((part, index) => {
          if (index > 0) {
            lines.push(line.root);
            line = startLine();
          }
          if (part) { line.parent.append(part); }
        });
        continue;
      }
      if (child.nodeType !== Node.ELEMENT_NODE) { continue; }
      const classes = child.tagName === "SPAN" ? [...child.classList].filter((name) => SCOPE_CLASS_PATTERN.test(name)) : [];
      if (classes.length === 0) {
        walk(child);
        continue;
      }
      open.push(classes);
      const span = createScopeSpan(classes);
      line.parent.append(span);
      line.parent = span;
      walk(child);
      open.pop();
      line.parent = line.parent.parentNode;
    }
  };
  walk(parsed);
  lines.push(line.root);
  return lines;
}

function createScopeSpan(classes) {
  const span = document.createElement("span");
  span.className = classes.join(" ");
  return span;
}
