# Fast Transfer

Fast Transfer is a portable Windows utility for copying, moving, renaming and recycling files. It uses native Windows Forms controls, keyboard shortcuts and a live activity box you can read with a screen reader.

## Get started

1. Download **Fast-Transfer-Portable.exe** from the [latest release](https://github.com/bashue1984/Fast-Transfer/releases/latest).
2. Choose a folder and install the three portable files there. Close any running copy before updating.
3. Open **Fast Transfer.exe**. Keep its configuration file and README beside it.

The app runs on 64-bit Windows 10 and 11 with .NET Framework 4.8. You can move the folder to a different drive. The portable installer can also extract to a new or empty folder with `Fast-Transfer-Portable.exe --extract "D:\Apps\Fast Transfer"`.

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
- Use **Ctrl+Shift+V** to enter a list of file and folder paths. **Delete** requests recycling, and **Shift+Delete** requests permanent deletion.
- The optional priority setting applies to your active Windows BITS transfers. Each cloud provider controls its own synchronization speed.

Read the [user guide](README.txt) for keyboard shortcuts, clipboard and path report behavior, cloud storage details and testing limits.

## Build on Windows

Run these commands from the source directory in PowerShell. Both scripts use the .NET Framework compiler included with Windows.

```powershell
.\build.ps1
.\build-portable.ps1 -SourceDirectory '.\out\Fast Transfer' -OutputFile '.\out\Fast-Transfer-Portable.exe'
```

The installer embeds only the executable, its configuration and the user guide. Build the renamer checks separately to exercise temporary files in the output directory.

```powershell
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /platform:x64 /out:out\FileRenameChecks.exe DuplicateCopyFinder.cs FileRenameEngine.cs FileRenameChecks.cs
if ($LASTEXITCODE -eq 0) { & .\out\FileRenameChecks.exe }
```

## License

Fast Transfer is available under the [MIT License](LICENSE).
