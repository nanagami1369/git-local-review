/** PR の Base と Head を「main ← feature」の形で並べる。 */
export function createBranchPair(pull) {
  const pair = document.createElement("span");
  pair.className = "branch-pair";
  const base = document.createElement("span");
  base.className = "branch-name";
  base.textContent = pull.base;
  const arrow = document.createElement("span");
  arrow.className = "range-arrow";
  arrow.textContent = "←";
  const head = document.createElement("span");
  head.className = "branch-name";
  head.textContent = pull.head;
  pair.append(base, arrow, head);
  pair.title = `${pull.head} を ${pull.base} に向けた PR`;
  return pair;
}
