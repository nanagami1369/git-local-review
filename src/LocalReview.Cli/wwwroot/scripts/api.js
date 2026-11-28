/**
 * サーバーの API を呼ぶ。本文があれば JSON で送る。
 * 失敗したら、サーバーが返したメッセージ（なければステータスコード）で Error を投げる。
 * 本文のない応答（202 / 204）は null を返す。
 */
export async function api(path, options = {}) {
  const response = await fetch(path, {
    ...options,
    headers: options.body ? { "Content-Type": "application/json" } : undefined,
  });
  if (!response.ok) {
    let message = `要求に失敗しました（${response.status}）`;
    try {
      const body = await response.json();
      if (body.message) { message = body.message; }
    } catch { /* 本文が JSON でない */ }
    throw new Error(message);
  }
  if (response.status === 202 || response.status === 204) { return null; }
  return response.json();
}
