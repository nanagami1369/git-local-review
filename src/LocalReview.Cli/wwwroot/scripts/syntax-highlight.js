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

/** これより長いファイルはハイライトしない（highlight.js が時間を使い切らないように）。 */
const HIGHLIGHT_MAX_LENGTH = 500_000;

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
 * 言語が決まらないファイルは null。
 */
export function highlightView(view) {
  if (highlightCache.has(view)) { return highlightCache.get(view); }
  const language = view.isBinary ? null : languageOf(view.change.path);
  let result = null;
  if (language) {
    result = {};
    for (const [side, cellName] of Object.entries(SIDE_CELLS)) {
      const cells = view.rows.filter((row) => !row.isGap).map((row) => row[cellName]).filter((cell) => cell);
      result[side] = highlightCells(cells, language);
    }
  }
  highlightCache.set(view, result);
  return result;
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
