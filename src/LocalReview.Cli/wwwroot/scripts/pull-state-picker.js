// PR 詳細のヘッダーの、PR の状態の表示と、状態を選ぶメニュー。
// 状態を変えると Claude Code に伝わるので、表示の切り替えのような押せば変わる形にせず、メニューを開いて選ぶ形にする。

import { createNote, createOption, createPopover } from "./popover.js";
import { PULL_STATES, pullStateInfo } from "./pull-states.js";

/** 状態のメニューを作る。選ばれたら onChoose(state) を呼ぶ（Promise を返せば、終わるまでトリガーを押せなくする）。 */
export function createPullStatePicker({ onChoose }) {
  const trigger = document.getElementById("pull-state-trigger");
  const list = document.getElementById("pull-state-options");
  let current = null;
  let useRemotePulls = false;

  const choose = async (value) => {
    popover.close();
    if (value === current) { return; }
    trigger.disabled = true;
    try {
      await onChoose(value);
    } finally {
      trigger.disabled = false;
    }
  };

  const renderOptions = () => {
    // リモート PR を使わない設定でも、今リモート PR の PR では今の状態として出す。
    const shown = PULL_STATES.filter((state) => state.value !== "Remote" || useRemotePulls || current === "Remote");
    list.replaceChildren(
      createNote("変えると Claude Code に伝わる"),
      ...shown.map((state) => createOption({
        title: state.label,
        meta: state.description,
        current: state.value === current,
        onChoose: () => choose(state.value),
      })));
  };

  const popover = createPopover(trigger, document.getElementById("pull-state-popover"), () => {
    renderOptions();
    list.querySelector(".picker-option.is-current")?.focus();
  });

  return {
    /** 今の状態と、リモート PR を使う設定かを表示に反映する。 */
    render(state, isRemoteEnabled) {
      current = state;
      useRemotePulls = isRemoteEnabled;
      trigger.textContent = pullStateInfo(state).label;
      if (!popover.isOpen()) { return; }
      renderOptions();
    },
  };
}
