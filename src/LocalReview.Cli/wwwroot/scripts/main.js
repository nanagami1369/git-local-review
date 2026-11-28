// 入口。URL から表示する画面を決める。/ は PR 一覧、/pulls/{id} は PR 詳細。

import { initPullListPage } from "./pull-list-page.js";
import { initPullPage } from "./pull-page.js";

const match = /^\/pulls\/([^/]+)$/.exec(location.pathname);
if (match) {
  initPullPage(decodeURIComponent(match[1]));
} else {
  initPullListPage();
}
