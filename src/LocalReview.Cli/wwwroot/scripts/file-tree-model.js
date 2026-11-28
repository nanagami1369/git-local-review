// 変更されたファイルのパスから作る、フォルダーのツリー。

function createFolderNode(name, path) {
  return { name, path, folders: new Map(), files: [] };
}

/**
 * パスからフォルダーのツリーを作る。
 * 子フォルダーが1つだけでファイルを持たないフォルダーは「src/Calc」のように1行にまとめる。
 */
export function buildTree(files) {
  const root = createFolderNode("", "");
  for (const file of files) {
    const parts = file.path.split("/");
    let node = root;
    for (const part of parts.slice(0, -1)) {
      if (!node.folders.has(part)) {
        node.folders.set(part, createFolderNode(part, node.path ? `${node.path}/${part}` : part));
      }
      node = node.folders.get(part);
    }
    node.files.push(file);
  }
  return compactTree(root);
}

function compactTree(node) {
  const compacted = new Map();
  for (const child of node.folders.values()) {
    let current = child;
    while (current.files.length === 0 && current.folders.size === 1) {
      const only = [...current.folders.values()][0];
      current = { ...only, name: `${current.name}/${only.name}` };
    }
    compacted.set(current.name, compactTree(current));
  }
  node.folders = compacted;
  return node;
}

/** 子フォルダーを名前順に並べる。 */
export function sortedFolders(node) {
  return [...node.folders.values()].sort((left, right) => left.name.localeCompare(right.name, "ja"));
}

/** フォルダー直下のファイルを名前順に並べる。 */
export function sortedFiles(node) {
  return [...node.files].sort((left, right) => fileName(left).localeCompare(fileName(right), "ja"));
}

/** パスのうちのファイル名。 */
export function fileName(file) {
  return file.path.slice(file.path.lastIndexOf("/") + 1);
}

/** フォルダーの配下（子フォルダーの中も含む）のファイル。 */
export function collectFiles(node) {
  return [...node.files, ...sortedFolders(node).flatMap(collectFiles)];
}

/** ツリーに表示される順（フォルダーが先、名前順）のファイル一覧。 */
export function filesInTreeOrder(files) {
  const ordered = [];
  const visit = (node) => {
    sortedFolders(node).forEach(visit);
    ordered.push(...sortedFiles(node));
  };
  visit(buildTree(files));
  return ordered;
}
