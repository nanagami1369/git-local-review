// 行の中で変わった範囲の強調。サーバーが求めた範囲（文字の位置と長さ）を、コードのセルの文字に重ねる。

/**
 * 要素の中の文字のうち、spans（{ start, length } の配列。位置の順に並び、重ならない）の範囲を
 * span.inline-change で囲む。シンタックスハイライトの span をまたぐ範囲は、テキストノードごとに分けて囲む。
 */
export function markInlineChanges(element, spans) {
  if (!spans || spans.length === 0) { return; }
  const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
  const textNodes = [];
  while (walker.nextNode()) { textNodes.push(walker.currentNode); }

  let nodeStart = 0;
  for (const textNode of textNodes) {
    const nodeEnd = nodeStart + textNode.length;
    let node = textNode;
    let position = nodeStart;
    for (const span of spans) {
      const start = Math.max(span.start, position);
      const end = Math.min(span.start + span.length, nodeEnd);
      if (start >= end) { continue; }
      if (start > position) {
        node = node.splitText(start - position);
        position = start;
      }
      const rest = end < nodeEnd ? node.splitText(end - position) : null;
      const mark = document.createElement("span");
      mark.className = "inline-change";
      node.replaceWith(mark);
      mark.append(node);
      if (!rest) { break; }
      node = rest;
      position = end;
    }
    nodeStart = nodeEnd;
  }
}
