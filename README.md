# Fast Transfer

Fast Transfer is a portable Windows utility for copying, moving, renaming and recycling files. It uses native Windows Forms controls, keyboard shortcuts and a live activity box you can read with a screen reader.

## Get started

1. Download **Fast-Transfer-Portable.exe** from the [latest release](https://github.com/bashue1984/Fast-Transfer/releases/latest).
2. Choose a folder and install the three portable files there. Close any running copy before updating.
3. Open **Fast Transfer.exe**. Keep its configuration file and README beside it.

The app runs on 64-bit Windows 10 and 11 with .NET Framework 4.8. You can move the folder to a different drive. The portable installer can also extract to a new or empty folder with `Fast-Transfer-Portable.exe --extract "D:\Apps\Fast Transfer"`.

## Deletion results in version 1.7.2

Fast Transfer now counts populated folders correctly when Windows processes their contents separately. After Windows finishes the batch, Fast Transfer checks each original path in turn. A confirmed removal counts immediately. Each unresolved item gets its own 20 seconds for the change to appear. These checks run in the background and never repeat a deletion.

**Live activity** shows which item is waiting and the final count. A successful deletion returns to the source list without another prompt. Skips, cancellations and errors remain visible.

## Incoming lists

Fast Transfer opens **Enter paths** with the paths already filled in when you drop files on the source list, launch the program with file paths or receive a new list. You can edit the text before choosing an action. **Escape** cancels. **Enter** inserts a new line. Each delete action still asks for confirmation.

It checks the optional files `Blocked-paths-reference.txt` beside the program and `%LOCALAPPDATA%\Codex\FastTransfer\review-paths.txt`. Reports must be UTF-8, up to 256 KB each. Empty reports and removals alone do not open a dialog. If you are in another application, the editor waits until you return. Choose **Help → Open reported paths** to reopen the current list. This works even when automatic clipboard copying is off.

## Add paths and delete a batch

Press **Ctrl+Shift+V** to open **Add paths**. Paste one full file or folder path per line with **Ctrl+V**. You can also type paths directly. Press **Enter** to start another line.

| In Add paths | What happens |
| --- | --- |
| **Add to source list** (Alt+A) | Adds the paths for later use. |
| **Delete** (Alt+D) | Adds and selects every entered path, then asks to send them to the Recycle Bin. |
| **Delete permanently** (Alt+P) | Adds and selects every entered path, then asks to delete them without the Recycle Bin. |

The two delete buttons include matching paths already in the list and exclude unrelated rows, even if those rows were selected. Deleting a folder includes its contents. Confirmations default to **No**. Removed items disappear from the source list. Cancelled or failed items remain available to retry.

## Rename titles

Press **F2**, choose files or a folder, and select **Preview**. A folder search suggests titles with a trailing article. Select individual files if you want to edit other names.

| Current name | Proposed name | Setting |
| --- | --- | --- |
| `jungle book the.mp3` | `the jungle book.mp3` | Default |
| `jungle book the.mp3` | `The Jungle Book.mp3` | Use Title Case |
| `01 - Jungle Book, The.MP3` | `01 - The Jungle Book.MP3` | Default |
| `Apple, An.flac` | `An Apple.flac` | Also move A and An |

Press **Space** to check a row or **F2** to edit its proposed name. **Rename checked** asks for confirmation. Files keep their extension and folder. Existing destinations and conflicting changes are skipped. Audio tags stay as they are.

## Other features

- Copy or cut in Explorer, pick a destination, and select **Paste here**. Choose how to handle existing names.
- Review the contents of conflict and numbered copies before sending identical copies to the Recycle Bin.
- With the source list focused, **Delete** requests recycling of the selection and **Shift+Delete** requests permanent deletion.
- The optional priority setting applies to your active Windows BITS transfers. Each cloud provider controls its own synchronization speed.

Read the [user guide](README.txt) for keyboard shortcuts, clipboard and path report behavior, cloud storage details and testing limits.

## Build on Windows

Run these commands from the source directory in PowerShell. Both scripts use the .NET Framework compiler included with Windows.

```powershell
.\build.ps1 -CheckPaths
.\build-portable.ps1 -SourceDirectory '.\out\Fast Transfer' -OutputFile '.\out\Fast-Transfer-Portable.exe'
```

The installer embeds only the executable, its configuration and the user guide. The optional **-CheckPaths** switch tests the Add paths controls and selection handling with temporary files and simulated deletion results. Build the renamer checks separately to exercise temporary files in the output directory.

```powershell
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /platform:x64 /out:out\FileRenameChecks.exe DuplicateCopyFinder.cs FileRenameEngine.cs FileRenameChecks.cs
if ($LASTEXITCODE -eq 0) { & .\out\FileRenameChecks.exe }
```

## License

Fast Transfer is available under the [MIT License](LICENSE).
