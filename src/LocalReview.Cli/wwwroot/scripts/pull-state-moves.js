// PR 詳細のヘッダーの、PR の状態のバッジと、PR を別の状態（行き先）に移すボタン。
// ボタンの言葉は一覧のタブの名前とそろえ、タブを見て「アーカイブできるらしい」と思った人がそのまま見つけられるようにする。

import { movesFrom, pullStateInfo } from "./pull-states.js";

/** 状態のバッジと行き先のボタンを作る。押されたら onMove(state) を呼ぶ（Promise を返せば、終わるまでボタンを押せなくする）。 */
export function createPullStateMoves({ onMove }) {
  const badge = document.getElementById("pull-state");
  const moves = document.getElementById("pull-moves");

  const move = async (value) => {
    const buttons = [...moves.querySelectorAll("button")];
    buttons.forEach((button) => { button.disabled = true; });
    try {
      await onMove(value);
    } finally {
      buttons.forEach((button) => { button.disabled = false; });
    }
  };

  return {
    /** 今の状態と、リモート PR を使う設定かを表示に反映する。 */
    render(state, useRemotePulls) {
      badge.textContent = pullStateInfo(state).label;
      badge.dataset.state = state;
      moves.replaceChildren(...movesFrom(state, useRemotePulls).map((target) => {
        const info = pullStateInfo(target);
        const button = document.createElement("button");
        button.type = "button";
        button.className = "pull-move";
        button.textContent = info.moveLabel;
        button.title = info.moveDescription;
        button.addEventListener("click", () => move(target));
        return button;
      }));
    },
  };
}
