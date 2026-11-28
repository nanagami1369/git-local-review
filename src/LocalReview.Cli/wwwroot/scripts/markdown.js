/**
 * PR の Description の Markdown のうち、見出し（#）、段落、箇条書き（- / * と 1. の番号付き）、太字（**）、
 * インラインコード、コードブロック、リンク（[文字](URL)）だけを表示に反映する。リンクは http / https だけを有効にする。
 * HTML は解釈せず、すべて文字として扱う。
 */
export function renderMarkdown(text) {
  const fragment = document.createDocumentFragment();
  const parts = text.split(/^```[^\n]*\n?/m);
  parts.forEach((part, index) => {
    if (index % 2 === 1) {
      const pre = document.createElement("pre");
      pre.className = "markdown-code";
      pre.textContent = part.replace(/\n$/, "");
      fragment.append(pre);
      return;
    }
    for (const block of part.split(/\n\s*\n/)) {
      if (block.trim()) { appendMarkdownBlock(fragment, block.trim().split("\n")); }
    }
  });
  return fragment;
}

/** 空行で区切られた1ブロックを、見出しは h、連続する箇条書きの行は ul / ol、それ以外は改行付きの p にして追加する。 */
function appendMarkdownBlock(container, lines) {
  let paragraph = null;
  let list = null;
  for (const line of lines) {
    const heading = /^(#{1,6})\s+(.*)$/.exec(line);
    if (heading) {
      paragraph = null;
      list = null;
      // ページの見出し（h1）より下の階層にする。
      const element = document.createElement(`h${Math.min(heading[1].length + 1, 6)}`);
      appendInlineMarkdown(element, heading[2]);
      container.append(element);
      continue;
    }
    const bullet = /^\s*[-*]\s+(.*)$/.exec(line);
    const numbered = bullet ? null : /^\s*\d+[.)]\s+(.*)$/.exec(line);
    const item = bullet ?? numbered;
    if (item) {
      paragraph = null;
      const tag = bullet ? "UL" : "OL";
      if (list?.tagName !== tag) {
        list = document.createElement(tag.toLowerCase());
        container.append(list);
      }
      const li = document.createElement("li");
      appendInlineMarkdown(li, item[1]);
      list.append(li);
      continue;
    }
    list = null;
    if (paragraph) {
      paragraph.append(document.createElement("br"));
    } else {
      paragraph = document.createElement("p");
      container.append(paragraph);
    }
    appendInlineMarkdown(paragraph, line);
  }
}

/** 1行の中のインラインコード、太字、リンクを反映して追加する。 */
function appendInlineMarkdown(container, line) {
  for (const piece of line.split(/(`[^`]+`|\*\*[^*]+\*\*|\[[^\]]+\]\([^)\s]+\))/)) {
    const link = /^\[([^\]]+)\]\(([^)\s]+)\)$/.exec(piece);
    if (/^`[^`]+`$/.test(piece)) {
      const code = document.createElement("code");
      code.textContent = piece.slice(1, -1);
      container.append(code);
    } else if (/^\*\*[^*]+\*\*$/.test(piece)) {
      const strong = document.createElement("strong");
      strong.textContent = piece.slice(2, -2);
      container.append(strong);
    } else if (link && /^https?:\/\//i.test(link[2])) {
      const anchor = document.createElement("a");
      anchor.href = link[2];
      anchor.target = "_blank";
      anchor.rel = "noopener noreferrer";
      anchor.textContent = link[1];
      container.append(anchor);
    } else if (piece) {
      container.append(piece);
    }
  }
}
