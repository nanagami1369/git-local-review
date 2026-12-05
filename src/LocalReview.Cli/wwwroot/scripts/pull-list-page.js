// PR 一覧の画面。リポジトリごとに PR を並べ、状態（アクティブ、リモート PR、アーカイブ済み）をタブで切り替える。

import { renderAgentState } from "./agent-state.js";
import { api } from "./api.js";
import { createBranchPair } from "./branch-pair.js";
import { formatDate } from "./format.js";
import { showError } from "./notifications.js";
import { listStateOf, pullStateInfo, stateFromListKey } from "./pull-states.js";
import { connectServer } from "./server-connection.js";
import { createSettingsPanel } from "./settings-panel.js";

/** タブに PR がないときの表示。 */
const EMPTY_MESSAGES = {
  Active: "PR はまだありません。Claude Code に「PR 出して」と頼むと起票されます。",
  Remote: "リモート PR はありません。GitHub などに PR を出したら、PR 詳細で状態を「リモート PR」にするとここに移ります。",
  Archived: "アーカイブ済みの PR はありません。",
};

/** PR の行。PR 詳細の「← 一覧」で同じタブに戻れるよう、開いたタブ（listState）をリンクに持たせる。 */
function createPullRow(pull, listState) {
  const li = document.createElement("li");
  const link = document.createElement("a");
  link.className = "pull-row";
  const listKey = pullStateInfo(listState).listKey;
  link.href = `/pulls/${encodeURIComponent(pull.id)}${listKey ? `?from=${listKey}` : ""}`;
  const id = document.createElement("span");
  id.className = "pull-id";
  id.textContent = pull.id;
  const title = document.createElement("span");
  title.className = "pull-row-title";
  title.textContent = pull.title;
  const updated = document.createElement("span");
  updated.className = "pull-row-updated";
  updated.textContent = formatDate(pull.updatedAt);
  updated.title = "最後に更新した日時";
  link.append(id, title, createBranchPair(pull), updated);
  li.append(link);
  return li;
}

/** PR 一覧の画面を始める。 */
export function initPullListPage() {
  const list = document.getElementById("pull-list");
  const tabs = [...document.querySelectorAll(".list-tab")];
  /** PR 一覧（/api/ui/pulls のレスポンスの pulls）。 */
  let pulls = [];
  /** リモート PR を使う設定か。設定を読み込むまでは使わないものとして描く。 */
  let useRemotePulls = false;
  /** URL のハッシュで選ばれているタブ。リモート PR を使わない設定のときは、表示ではアクティブに読み替える。 */
  let requestedState = stateFromListKey(location.hash.slice(1));

  /** 表示しているタブ。リモート PR のタブは、使う設定のときだけある。 */
  const currentState = () => listStateOf(requestedState, useRemotePulls);

  const render = () => {
    const listState = currentState();
    const counts = { Active: 0, Remote: 0, Archived: 0 };
    for (const pull of pulls) { counts[listStateOf(pull.state, useRemotePulls)] += 1; }
    for (const tab of tabs) {
      const tabState = tab.dataset.state;
      tab.hidden = tabState === "Remote" && !useRemotePulls;
      tab.textContent = `${pullStateInfo(tabState).label} ${counts[tabState]}`;
      tab.classList.toggle("is-current", tabState === listState);
      tab.setAttribute("aria-pressed", String(tabState === listState));
    }

    const shown = pulls.filter((pull) => listStateOf(pull.state, useRemotePulls) === listState);
    if (shown.length === 0) {
      const message = document.createElement("p");
      message.className = "pull-list-empty";
      message.textContent = EMPTY_MESSAGES[listState];
      list.replaceChildren(message);
      return;
    }

    // リポジトリごとにまとめ、リポジトリの中は更新日時の新しい順。リポジトリは一番新しい PR の順。
    const groups = new Map();
    for (const pull of [...shown].sort((left, right) => right.updatedAt.localeCompare(left.updatedAt))) {
      if (!groups.has(pull.repositoryKey)) { groups.set(pull.repositoryKey, []); }
      groups.get(pull.repositoryKey).push(pull);
    }
    const fragment = document.createDocumentFragment();
    for (const group of groups.values()) {
      const section = document.createElement("section");
      section.className = "repository-group";
      const heading = document.createElement("h2");
      heading.className = "repository-heading";
      heading.textContent = group[0].repository;
      if (group[0].repositoryMissing) {
        const missing = document.createElement("span");
        missing.className = "repository-missing";
        missing.textContent = "リポジトリが見つかりません";
        heading.append(missing);
      }
      const rows = document.createElement("ul");
      rows.className = "pull-rows";
      for (const pull of group) { rows.append(createPullRow(pull, listState)); }
      section.append(heading, rows);
      fragment.append(section);
    }
    list.replaceChildren(fragment);
  };

  const load = async () => {
    try {
      const response = await api("/api/ui/pulls");
      pulls = response.pulls;
      render();
    } catch (error) {
      showError(error);
    }
  };

  document.getElementById("pull-list-page").hidden = false;
  for (const tab of tabs) {
    tab.addEventListener("click", () => {
      requestedState = tab.dataset.state;
      // 再読み込みしても同じタブを開けるよう、開いているタブは URL に残す。
      const listKey = pullStateInfo(requestedState).listKey;
      history.replaceState(null, "", listKey ? `/#${listKey}` : "/");
      render();
    });
  }
  const settingsPanel = createSettingsPanel({
    onChange: (settings) => {
      useRemotePulls = settings.useRemotePulls;
      render();
    },
  });
  const connection = connectServer({
    pullId: null,
    // 1つでもリポジトリを待ち受けていれば、待機中と出す。
    onAgent: (repositoryKeys) => renderAgentState(repositoryKeys.length > 0),
    onReconnected: () => {
      settingsPanel.reload();
      load();
    },
    onPull: load,
    onSettings: settingsPanel.apply,
  });
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && !connection.isStopped()) { load(); }
  });
  load();
}
