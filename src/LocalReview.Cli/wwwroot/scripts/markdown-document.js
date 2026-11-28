// Markdown のレンダリング（PR の Description と、差分ビューのプレビュー）。
//
// 解釈は markdown-it（CommonMark と表・取り消し線）に任せ、HTML のタグは解釈しない（html: false で文字として出る）。
// markdown-it が返す HTML はそのまま DOM に入れない。DOMParser で読み（スクリプトは動かない）、
// 許可した要素と属性だけを自前の要素に組み直す。
// - リンクは http / https だけを有効にし、新しいタブで開く。それ以外（相対パス、ページ内の # など）は文字にする
// - 画像は読み込まない（相対パスは解決できず、外部の画像は勝手に通信が起きるため）。代わりに代替テキストを出す
// - コードブロックは、言語が書いてあれば highlight.js で色を付ける
// markdown-it は vendor のスクリプトがグローバルの markdownit として読み込む。

import { highlightCode } from "./syntax-highlight.js";

/** 組み直すときに残す要素。ここにない要素は、中身だけを残す。 */
const ALLOWED_TAGS = new Set([
  "H1", "H2", "H3", "H4", "H5", "H6", "P", "BR", "HR", "BLOCKQUOTE", "UL", "OL", "LI",
  "PRE", "CODE", "EM", "STRONG", "S", "TABLE", "THEAD", "TBODY", "TR", "TH", "TD",
]);

/** 表のセルの揃え。markdown-it は style="text-align:…" で出す。 */
const TEXT_ALIGN_PATTERN = /^text-align:(left|center|right)$/;

/** 作った markdown-it。最初に使うときに作る。 */
let parser = null;

/** markdown-it を作る。ブロックの要素に、元のファイルの何行目から何行目か（0 始まり、終わりは含まない）を付ける。 */
function createParser() {
  const markdown = markdownit({ html: false, linkify: false, typographer: false });
  markdown.core.ruler.push("source_lines", (state) => {
    for (const token of state.tokens) {
      if (!token.map || token.nesting === -1) { continue; }
      token.attrSet("data-source-start", String(token.map[0]));
      token.attrSet("data-source-end", String(token.map[1]));
    }
  });
  return markdown;
}

/**
 * Markdown の文字をレンダリングした DocumentFragment を返す。
 * ブロックの要素は data-source-start / data-source-end に、元の文字の何行目から何行目か（0 始まり、終わりは含まない）を持つ。
 * markdown-it が読み込めていなければ null。
 */
export function renderMarkdownDocument(text) {
  if (typeof markdownit === "undefined") { return null; }
  parser ??= createParser();
  const parsed = new DOMParser().parseFromString(parser.render(text), "text/html");
  const fragment = document.createDocumentFragment();
  appendRebuilt(fragment, parsed.body);
  return fragment;
}

/** 読んだ要素の子を、許可した要素と属性だけで組み直して追加する。 */
function appendRebuilt(container, source) {
  for (const child of source.childNodes) {
    if (child.nodeType === Node.TEXT_NODE) {
      container.append(child.data);
    } else if (child.nodeType === Node.ELEMENT_NODE) {
      container.append(rebuildElement(child));
    }
  }
}

/** 要素を1つ組み直す。許可していない要素は、中身だけを返す。 */
function rebuildElement(source) {
  if (source.tagName === "A") { return rebuildLink(source); }
  if (source.tagName === "IMG") { return createImageText(source); }
  if (source.tagName === "PRE") { return rebuildCodeBlock(source); }
  if (!ALLOWED_TAGS.has(source.tagName)) {
    const fragment = document.createDocumentFragment();
    appendRebuilt(fragment, source);
    return fragment;
  }
  const element = createElementFrom(source);
  appendRebuilt(element, source);
  return element;
}

/** 同じ名前の要素を作り、残す属性（元の行、番号付きの箇条書きの開始番号、表のセルの揃え）だけを写す。 */
function createElementFrom(source) {
  const element = document.createElement(source.tagName.toLowerCase());
  for (const name of ["data-source-start", "data-source-end"]) {
    const value = source.getAttribute(name);
    if (value && /^\d+$/.test(value)) { element.setAttribute(name, value); }
  }
  const start = source.getAttribute("start");
  if (source.tagName === "OL" && start && /^\d+$/.test(start)) { element.setAttribute("start", start); }
  const align = TEXT_ALIGN_PATTERN.exec(source.getAttribute("style") ?? "");
  if (align && (source.tagName === "TH" || source.tagName === "TD")) { element.style.textAlign = align[1]; }
  return element;
}

/** リンク。http / https なら新しいタブで開くリンクに、それ以外は文字にする（行き先はツールチップに出す）。 */
function rebuildLink(source) {
  const href = source.getAttribute("href") ?? "";
  const isWeb = /^https?:\/\//i.test(href);
  const element = document.createElement(isWeb ? "a" : "span");
  if (isWeb) {
    element.href = href;
    element.target = "_blank";
    element.rel = "noopener noreferrer";
  } else {
    element.className = "markdown-inactive-link";
  }
  element.title = href;
  appendRebuilt(element, source);
  return element;
}

/** 画像の代わりの文字。代替テキスト（なければ画像のパス）を出し、パスはツールチップに出す。 */
function createImageText(source) {
  const src = source.getAttribute("src") ?? "";
  const element = document.createElement("span");
  element.className = "markdown-image";
  element.textContent = source.getAttribute("alt") || src;
  element.title = `画像（表示しません）: ${src}`;
  return element;
}

/** コードブロック。言語が書いてあり highlight.js が対応していれば色を付ける。 */
function rebuildCodeBlock(source) {
  const pre = createElementFrom(source);
  const sourceCode = source.querySelector("code");
  const code = sourceCode ? createElementFrom(sourceCode) : document.createElement("code");
  const text = (sourceCode ?? source).textContent.replace(/\n$/, "");
  const language = /(?:^|\s)language-(\S+)/.exec(sourceCode?.className ?? "")?.[1];
  code.append(highlightCode(text, language) ?? text);
  pre.append(code);
  return pre;
}
