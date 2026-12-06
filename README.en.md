# LocalReview

Claude Code has finished the task you gave it. Eight commits, sixteen files touched. Before you open a PR for your team, you want to read through it yourself once. But the PR view you're used to only exists after you push.

LocalReview opens that view on your machine, before anything leaves it.

![The Files tab of a pull request: the file list on the left, a side-by-side diff on the right](docs/images/files.png)

## Ask Claude Code to open a PR

On the branch you are working on, tell Claude Code to open a PR. It writes a title and a description, opens the PR in your browser, and waits for you to finish reviewing.

![The Overview tab, showing the description Claude Code wrote](docs/images/overview.png)

## Review everything since the branch point

The diff runs from where your branch split off to the current state of your working tree, uncommitted changes included. When Claude Code edits a file, the diff on screen updates.

To see only what changed since your last look, pick a commit as the base in the 変更前 (Before) picker.

![The base picker, listing the commits you can compare from](docs/images/range.png)

## Mark files as you go

Mark each file Reviewed, Pending, or Rejected to keep track of where you are. Like Viewed on GitHub, a file goes back to unreviewed when its content changes. These marks are your own notes; Claude Code never sees them.

## Tell Claude Code what to fix

Select some code and press Ctrl+Shift+C to copy its location and contents. Paste that into Claude Code along with what you want changed. The fix shows up in the diff.

## Archive the PR when you're done

Press アーカイブ (Archive) in the top right. Claude Code, which has been waiting on this PR, gets notified and stops waiting.

When you are ready to open the real PR on GitHub or Azure DevOps, copy the title and description over. Approvals and merges happen there.

## All your PRs in one list

PRs from Claude Code sessions running in other repositories and worktrees show up in the same list.

![The PR list](docs/images/pull-list.png)

## Keep following a PR after it's on GitHub

Turn on リモート PR を使う (Use remote PRs) in 設定 (Settings), then move the PR with リモート PR にする (Make remote PR). Claude Code keeps waiting on it, and the fixes it makes in response to reviews on GitHub show up in the same PR here.

## Requirements

- Windows
- git
- .NET 10 SDK (the installer builds from source)
- Claude Code

## Install

```powershell
git clone https://github.com/nanagami1369/git-local-review.git
cd git-local-review
pwsh -ExecutionPolicy Bypass -File scripts\install.ps1
```

The script builds everything and adds it to your PATH. It installs the `lr` command and a Claude Code skill that lets Claude Code open PRs with `lr`.

Once `lr --version` works in a new terminal, you can ask Claude Code to open a PR.

<details>
<summary>Install location and updating</summary>

`lr` goes into `%LOCALAPPDATA%\Programs\LocalReview` and the skill into `~\.claude\skills\local-review`. To put `lr` somewhere else, pass `-InstallDirectory <folder>` to `install.ps1`.

To update, `git pull` and run `install.ps1` again. If lr is running, stop it first with `lr stop`.

</details>

<details>
<summary>Commands</summary>

Claude Code normally runs these through the skill. The ones you will use yourself are mostly `lr open` and `lr stop`.

| Command | What it does |
|---|---|
| `lr open [<PR ID>]` | Opens the review screen. Without a PR ID, opens the PR list. Starts the server if it is not running |
| `lr status` | Shows the server and `lr wait` status, and the number of active and remote PRs in this repository |
| `lr stop` | Stops the server |
| `lr pr create --base <branch> --title <title> [--head <branch>] [--body <text> \| --body-file <file>]` | Creates a PR. `--head` defaults to the current branch. `--body-file -` reads from standard input |
| `lr pr edit <PR ID> [--title] [--body \| --body-file] [--base]` | Changes a PR's title, description, or base |
| `lr pr list [--archived \| --all]` | Prints this repository's PRs as JSON. By default, everything except archived PRs |
| `lr pr show <PR ID>` | Prints a PR's details as JSON |
| `lr pr unarchive <PR ID>` | Moves an archived PR back to active |
| `lr wait [--pull <PR ID>,<PR ID>...]` | Waits until one of the PRs changes state and prints it as JSON. Without `--pull`, waits on the PR for the current working tree's branch |

There is one server per user. It stops on its own after 30 minutes with no browser and no `lr wait` connected. PRs and their statuses are saved, so `lr open` picks up where you left off.

</details>

## License

[MIT License](LICENSE)

The UI bundles highlight.js (BSD-3-Clause) and highlightjs-cshtml-razor (CC0-1.0) for syntax highlighting, and markdown-it (MIT) for rendering Markdown. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the notices.

## Development

```powershell
dotnet build
dotnet test
```

The design is described in [docs/design.md](docs/design.md).
