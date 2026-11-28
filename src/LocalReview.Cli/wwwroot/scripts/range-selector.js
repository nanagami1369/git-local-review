// 範囲セレクター（変更前 → 変更後）と、Head をチェックアウトしている作業ツリーの表示。

import { formatDate } from "./format.js";
import { createNote, createOption, createPopover } from "./popover.js";
import { renderPoint } from "./point-view.js";
import { currentFromItem, currentToItem, linePoints, pointLabel, positionOf, previousHeadItems } from "./range-points.js";

/**
 * 範囲セレクターを作る。選び直されたら、新しい選択（{ from, to }）で onChange を呼ぶ。
 * 変更前を選ぶと、変更後は最新に戻す（空にはしないので、いつでも正しい差分が出る）。
 */
export function createRangeSelector({ onChange }) {
  const worktreeName = document.getElementById("worktree-name");
  let range = null;

  const createEnd = (end) => {
    const trigger = document.getElementById(`${end}-trigger`);
    const list = document.getElementById(`${end}-options`);
    const popover = createPopover(trigger, document.getElementById(`${end}-popover`), () => {
      renderOptions(end, list, popover);
      list.querySelector(".picker-option.is-current")?.focus();
    });
    return { trigger, popover };
  };
  const ends = { from: createEnd("from"), to: createEnd("to") };

  const choose = (popover, selection) => {
    popover.close();
    onChange(selection);
  };

  const renderOptions = (end, list, popover) => {
    list.replaceChildren();
    const points = linePoints(range);
    const fromPosition = positionOf(range, range.selection.from);
    const toPosition = positionOf(range, range.selection.to);
    for (let position = points.length - 1; position >= 0; position--) {
      const item = points[position];
      if (end === "from" && item.isLatest) { continue; }
      if (end === "to" && item.isMergeBase) { continue; }
      let meta;
      if (item.isWorkingTree) {
        meta = "未コミットの変更を含む現在の状態";
      } else if (item.isLatest) {
        meta = "Head のコミット（どの作業ツリーでもチェックアウトしていない）";
      } else if (item.isMergeBase) {
        meta = `${range.base} と分かれた地点`;
      }
      list.append(createOption({
        title: pointLabel(item),
        meta,
        chips: item.isMergeBase ? ["分岐点"] : item.isLatest && !item.isWorkingTree ? ["最新"] : [],
        labels: item.commit?.labels,
        // 変更前はいつでも全部選べる（選ぶと変更後がデフォルトに戻る）。変更後は変更前より新しいポイントだけ。
        disabled: end === "to" && position <= fromPosition,
        current: end === "from" ? position === fromPosition : position === toPosition,
        onChoose: () => {
          const selection = { ...range.selection, [end]: item.point };
          if (end === "from") { selection.to = { kind: "Latest" }; }
          choose(popover, selection);
        },
      }));
    }
    if (range.isLineTruncated) {
      list.append(createNote(`コミット列が長いため、新しい方から ${range.line.length} 件だけ表示しています。`));
    }
    const previousHeads = previousHeadItems(range);
    if (end === "from" && previousHeads.length > 0) {
      list.append(createNote("以前の Head（rebase や force push で今のコミット列から外れたもの）"));
      for (const item of previousHeads) {
        list.append(createOption({
          title: pointLabel(item),
          meta: item.isAvailable
            ? `${formatDate(item.recordedAt)} に記録。Base 側の変更を取り込んでいれば、それも差分に入る`
            : "コミットが gc されたため、選べません",
          chips: ["以前の Head"],
          disabled: !item.isAvailable,
          current: fromPosition === -1 && range.selection.from.sha === item.point.sha,
          onChoose: () => choose(popover, { from: item.point, to: { kind: "Latest" } }),
        }));
      }
    }
  };

  const renderTrigger = (trigger, item) => {
    renderPoint(trigger, item);
    trigger.title = item.commit ? `${item.commit.sha}\n${item.commit.subject}` : "";
  };

  return {
    /** 範囲を表示に反映する。 */
    render(newRange) {
      range = newRange;
      if (!range) { return; }
      renderTrigger(ends.from.trigger, currentFromItem(range));
      renderTrigger(ends.to.trigger, currentToItem(range));
      worktreeName.textContent = range.workTreeRoot ? `作業ツリー: ${range.workTreeRoot}` : "作業ツリー: なし（コミット済みの内容だけ）";
      worktreeName.title = range.workTreeRoot
        ? "Head をチェックアウトしている作業ツリー。未コミットの変更も差分に含みます。"
        : "Head はどの作業ツリーでもチェックアウトしていないので、コミット済みの内容だけを表示します。";
    },
  };
}
