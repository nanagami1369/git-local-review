// 選択の範囲が、要素の中の文字をどこまで含むかを調べる。

/**
 * 選択の範囲が、要素の中の文字を1文字以上含むか。範囲の端が要素の先頭や末尾にちょうど触れているだけなら含まない。
 * @param {Range} range 選択の範囲。
 * @param {Element} element 調べる要素。
 * @returns {boolean} 含むなら true。
 */
export function hasSelectedText(range, element) {
  if (!range.intersectsNode(element)) { return false; }
  const part = document.createRange();
  part.selectNodeContents(element);
  if (range.compareBoundaryPoints(Range.START_TO_START, part) > 0) { part.setStart(range.startContainer, range.startOffset); }
  if (range.compareBoundaryPoints(Range.END_TO_END, part) < 0) { part.setEnd(range.endContainer, range.endOffset); }
  return part.toString().length > 0;
}

/**
 * 選択した文字を含む要素のうち、いちばん内側のものだけを返す。ほかの候補を中に含む要素は除く。
 * @param {Range} range 選択の範囲。
 * @param {Iterable<Element>} candidates 候補の要素（文書の順）。
 * @returns {Element[]} 選択した文字を含む、いちばん内側の要素（文書の順）。
 */
export function innermostSelected(range, candidates) {
  const selected = [...candidates].filter((element) => hasSelectedText(range, element));
  return selected.filter((element) => !selected.some((other) => other !== element && element.contains(other)));
}
