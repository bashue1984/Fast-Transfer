FAST TRANSFER 1.7.2

Portable file copy and move utility for Windows 10/11 x64 with .NET Framework 4.8.
Keep Fast Transfer.exe and Fast Transfer.exe.config together. No installer,
ChatGPT/Codex subscription, credits, API key or Internet connection is required
for local file transfers. Copy this whole folder to another computer to use it.
You can also run the portable installer and choose a folder. Open Fast Transfer.exe
in that folder to start the app. Close it before updating an existing copy.

QUICK START
1. Copy or cut files/folders in Windows Explorer as usual.
2. Open Fast Transfer.exe and choose the Destination folder with Browse.
3. Choose Paste here. Explorer Copy means copy; Explorer Cut means move.

Alternatively, Add files or Add folder, choose Copy or Move, and Start transfer.
The source list supports multiple selections. Its Copy/Cut buttons (Ctrl+C/X)
place the selected entries on the Windows clipboard; Paste here uses those
entries. Ctrl+V works when the source list has focus. Text boxes retain normal
Windows text editing. Remove from list changes the list without deleting files.
Drop files on the source list or pass paths when starting the EXE to open
Enter paths with those files and folders already filled in. Choose Add to source
list to use the files for a transfer. Add files and Add folder still add directly.

ADD PATHS
Choose Add paths, or press Ctrl+Shift+V, to open an editable text box.
Paste or type one absolute file/folder path per line. Paths copied with Explorer's
Copy as path can keep their surrounding double quotes. Blank lines and duplicate
paths are ignored. Use Ctrl+A to select all, Ctrl+C to copy, Ctrl+X to cut text,
and Ctrl+V to paste. Copy text copies the whole box. Enter inserts a new line.
Choose Add to source list (Alt+A) to add entries for later use.
Choose Delete (Alt+D) to send the entered paths to the Recycle Bin, or
Delete permanently (Alt+P) to bypass it. Either button adds the paths, selects
all paths from the box and asks for confirmation. You can skip selecting them
by hand. Previously listed paths are included only if you enter them again.
Deleting a folder includes its contents. Both confirmations default to No.
The whole batch is checked before confirmation. If a path is missing or
unsupported, correct the list and try again. A folder and its contents count
as one top-level item when Windows reports completion.
After success, you return to the source list without an extra OK prompt.
Live activity records the count. Cancelled and failed items
remain available to retry. Cancel in the path editor discards the box.
Correct any invalid lines before continuing.
Ctrl+Shift+V starts with a blank box. Incoming lists fill the same editor directly.
It checks path format only; availability is checked when you use the files.

In a long deletion confirmation, use Tab to reach the full, read-only path
list. Press Escape to cancel. You can use Ctrl+A and Ctrl+C to copy the list.

All controls are native Windows Forms controls with names exposed to screen
readers. Tab and Shift+Tab move between controls. Alt+A adds files; Alt+O adds
a folder; Alt+D focuses Destination; Alt+B browses; Alt+P pastes; Alt+S starts;
Alt+N cancels. Live activity can be read in the read-only text box (Alt+L).

You may change source/destination folders for every transfer. Drive letters are
not fixed. D:\Dropbox is just the initial destination when it exists. Local
folders, external drives and accessible UNC network shares are supported.
For a backup, use Copy to another drive/independent location. Move relocates the
files. A second folder on the same failing drive is not a separate backup.

RENAME FILES
Press F2 or choose File > Rename files. The renamer starts with the selected
source entries. You can choose files, choose a folder, or type or paste full
paths, one per line. Choosing files or a folder replaces the paths in this box.

Choose Preview (Alt+P) to see current names, proposed names and folders.
The default moves a final word "the" to the front and keeps the original case.
For example, "jungle book the.mp3" becomes "the jungle book.mp3" and
"01 - Jungle Book, The.MP3" becomes "01 - The Jungle Book.MP3".
Use Title Case gives "The Jungle Book.mp3" for the lowercase example.
It can change acronyms too. "Also move A and An" and "Include subfolders"
are optional. Changes to paths or options clear the preview and any edits.

A folder preview shows matching titles only. Choose individual files to rename
any of them manually. On a preview row, press F2 or choose Edit name. Type the
new name without the extension. Update preview checks that row if it has changed.
Use Space to check or uncheck a row, or choose Check all changes. Choose Rename
checked and confirm. The renamer keeps the folder, extension and file contents.
It does not edit audio tags. Existing targets, conflicting proposals and files
that changed after the preview are skipped. See Live activity for the reason.
Completed changes update the main source list. Cancelling leaves completed
renames in place. Synced folders may propagate changes to your other devices.

DELETE
The delete buttons are in Add paths. For items already in the source list,
select entries there and press Delete to request the Recycle Bin through the
native Windows Shell. Press Shift+Delete to bypass recycling.
Both actions show the selected paths and require your confirmation, defaulting
to No. Windows also provides its own progress, error and applicable confirmation
dialogs. If a location cannot recycle, Windows may offer permanent deletion;
read that warning before proceeding. Recycling does not free disk space until
the Recycle Bin is emptied. Deleting synced files can also remove cloud copies.

Deletion acts only on the items you select. Whole drives/share roots, device and
stream paths are rejected. Shell delete supports selected paths up to 259
characters here; longer selected paths are rejected explicitly, and Windows may
also refuse long descendants. Version 1.7.2 fixes an undercount when Windows
processes a folder and its contents separately.

After Windows finishes the whole operation, Fast Transfer checks the original
paths in turn. Confirmed removals count immediately. Each unresolved item gets
a fresh 20 seconds. The time Windows spent deleting the files does not count.
You can read progress in Live activity while the checks run. Fast Transfer
never repeats the deletion. A timeout identifies the remaining or unverifiable
path. Windows can still report genuine errors or ask for input during deletion.

If Windows finishes a batch without an error
but omits an individual confirmation, Fast Transfer checks that the item was
present before deletion and is now missing from an accessible local drive.
A skipped item, an inaccessible location or a cancelled batch cannot trigger
this fallback. The count refers to removal from the original location.

FIND DUPLICATE COPIES
Choose Find duplicate copies from the main window or File menu, choose a folder,
and select Scan. Include subfolders checks each folder separately; copies in
different folders are not combined. Nothing is deleted by scanning.

Recognized suffixes include -conflict1, (conflict1), _conflict 2, conflict3,
[conflict4], (1), (2), and [3], before the file extension or after the full file
name. Stacked suffixes and compound extensions such as .tar.gz are supported.
Arbitrary bare number/version suffixes,
such as document-2026, are not treated as copies.

Only matching name families with identical file contents are offered. Each pair
is compared by size, SHA-256 and full byte comparison. The plain original name
is preferred; if only numbered/conflict copies exist, one copy is kept. Files
with different contents are kept. The list shows the copy and the file to keep;
select a row to read both complete paths in the details box. Use Space to check
a row, or Select all copies. All rows initially remain unchecked.

Choose Recycle checked and confirm to remove the checked copies. Contents and
file identities are checked again, and the retained copies stay open against
writes and deletion while Windows processes the selected files. Changed or
unavailable files stop preparation; scan again to refresh the preview. Successful
removals disappear from the results; failures remain with live error details.
Only files are offered, not whole folders. Links/junctions and files with extra
NTFS data streams (including download Zone.Identifier tags) are retained, with
the reason shown in Live activity. Reading
cloud-only files can download them and use local disk space and bandwidth.
The Recycle Bin and synced-file considerations above apply here too.

Checks run in the background. Cancel check stops scanning or final comparisons;
once Windows recycling starts, use the Windows dialog to cancel that operation.
Close waits for background checks to finish stopping. Activity is live only.

AUTOMATIC LIST REFRESH
After deletion and about every five seconds while idle, the app checks only the
paths already listed. Confirmed missing local items are removed from the source
list and from Blocked-paths-reference.txt beside the executable, if present.
The local inbox is updated too. This also handles files you
delete in Explorer and stale child entries when their parent folder is gone.
The check updates lists and report text. It never deletes a listed file.
Unavailable drives, network locations, access errors and uncertain paths through
links/cloud folders are retained. Existing cloud placeholders remain listed.
Paths that never existed are removed once their absence can be confirmed.
The app does not scan chats or discover additional files. Report refresh errors
appear in Live activity. Closing waits for the current check to stop.

AUTOMATIC REPORT COPY
Automatically copy remaining report paths is enabled when the app starts.
It copies only the path text from Blocked-paths-reference.txt beside the program,
on the first available check and when that list changes. Uncheck it to stop
automatic copying. Enter paths still works with copying off.
If you copy something else, automatic updates pause to preserve your clipboard.
Choose Copy report paths or turn the checkbox off and on to resume copying.
When no paths remain, the app clears only text it previously copied during this
session, and only if the clipboard still contains that text. It never clears
unrelated clipboard contents. Clipboard activity is not saved to a log.

INCOMING PATHS
Enter paths opens with the available path lines when Fast Transfer starts or
when a report gains paths. The two optional UTF-8 reports are limited to 256 KB
each. Their locations are
    Blocked-paths-reference.txt beside the executable
    %LOCALAPPDATA%\Codex\FastTransfer\review-paths.txt

The box is editable. Read the paths, make changes if you want, and choose an
action. Escape closes it without adding, transferring or deleting anything.
Both deletion actions still require confirmation. Enter inserts a line break.
There is no separate review window. The editor does not read the clipboard.
It ignores headings and empty reports. Reports that change together share a
box with duplicate lines removed. Large lists open in separate batches.
Unchanged reports and ordinary removals do not reopen the editor.
To see remaining paths again, choose Help > Open reported paths.

If another application has focus, Fast Transfer waits until you return to it.
A list that arrives while you edit waits for the next idle check. Your draft
is never overwritten. Fast Transfer checks only the two named reports. It
does not read chats or retry blocked actions.

SPEED AND BACKGROUND TRANSFERS
There is no transfer rate limit. Up to 8 files copy in parallel by default;
Parallel workers can be set from 1 to 32. More workers can be slower on a single
mechanical disk or with some cloud providers. Large copies use Windows unbuffered
I/O. Same-volume moves use a filesystem rename where possible, avoiding recopying.
The computer is kept awake while a transfer is active, then normal sleep resumes.

The optional BITS checkbox promotes active Windows BITS uploads/downloads owned
by your account to foreground priority while open. It does not resume paused
jobs or take over other users' jobs. Original priorities are restored when the
option is disabled or the app closes. A tiny crash-recovery record lives at:
%LOCALAPPDATA%\Codex\FastTransfer\bits-priorities.txt
If forcibly terminated, open the app with BITS enabled to recover those priorities.
This is a recovery record, not a transfer log.

BITS does not control Sync.com, Dropbox, browser downloads, or all Windows Update
traffic. This tool cannot guarantee full upload/download bandwidth, bypass server
limits, or make a stopped cloud client work. Cloud-only source files are read
through their provider, which may need to download them. Parallel reads can help
when the provider supports them; its own limits still apply. Moving within a cloud
folder may be an immediate local rename, while cloud synchronization continues.
A completed local copy into a cloud folder does not confirm a completed upload.

Sync's documented factors include indexing, integrity checks, encryption, disk
space and many small files. Its Windows app does not document a universal speed
override for another application to set. Do not raise unrelated services or
disable antivirus to chase bandwidth. Dropbox's current documented option is
Preferences > Network > Custom bandwidth; off lets Dropbox manage performance.

EXISTING FILES AND MOVES
Skip existing is the default. Replace existing publishes a completed temporary
copy over the target. Keep both chooses an unused numbered name. Folder trees
merge under Skip/Replace; destination-only files are never removed. Keep both
uses a separate root folder when its name already exists.

Overlapping source/output trees and ambiguous duplicate targets are rejected.
The tool does not bypass access permissions, unlock files, force-close apps, or
mirror/delete destination extras. Cross-volume moves remove each source file
only after a successful Windows copy, size check and source identity/size/time
verification. This is not a cryptographic verification of every transferred file.
If removal fails, the successful destination copy and source both remain.

Cancel stops remaining work. Files already transferred stay where they are;
unfinished sources are retained. Incomplete temporary files are removed when
possible; any cleanup failure reports its exact path in Live activity. Moving
files out of a synced source folder can also remove them from that cloud account.

Symbolic links and junctions are not followed during recursive copies. They are
reported as retained/errors. A same-volume whole-folder rename preserves its
contents, including links, without traversing them. Native file metadata is
copied; newly created directory ACLs/timestamps are not cloned from the source.
Whole-folder fast renames count as one item rather than every nested file.

Progress and errors are live only; no transfer transcript is saved. Copy needed
messages from Live activity before closing. Failed/skipped items are reported.

VALIDATION
Version 1.7.2 checks cover 21 items, including 14 populated directories.
They also cover an immediate result, a delayed result, a fresh deadline
for the next item and a timeout that leaves the remaining file untouched.
Version 1.7.1 checks covered a batch of 19 temporary files and folders,
missing confirmations, skips, cancellation, errors and the quiet return to
the source list. They simulate disappearance by moving the fixtures.
A separate Windows Shell test also removed 19 disposable items and verified
that Fast Transfer counted all 19 without errors. No user files were used.
Version 1.7 checks cover both incoming lists, duplicates, empty reports,
temporary outages, removals, repeated additions, large batches, drag and
launch input, and editing without submitting. No test requires your files.

Version 1.6 checks cover the Add paths controls, confirmation defaults,
multiline input, duplicate paths, unrelated selections, cancellation and
partial completion. These checks use temporary files and simulated deletion
results. They do not send files to the Recycle Bin or test NVDA speech.

Version 1.5 passed 48 renamer checks on temporary files, including title
matching, unchanged contents, Unicode, capitalization, manual edits, collisions,
changes after preview and cancellation partway through a batch.

Version 1.4 passed 47 duplicate checks covering matching name formats, different contents,
same-folder grouping, retained originals, changed/missing files, cancellation,
write/delete sharing protection, compound extensions, and alternate-stream
retention before and after the preview. The native Shell controller also passed
25 read-only validation/COM checks, including last-moment validator rejection.
Actual Shell recycling and physical NVDA speech have not been tested for the
new duplicate dialog. No user files were scanned or deleted during development.

Version 1.3 passed 20 metadata decision checks, 13 report-update checks, and 22
clipboard-state checks using an injected clipboard backend. These checks did
not delete any listed files or change the real clipboard. Report writes exclude
concurrent writers and try to restore the prior text on a caught write error;
they are not a power-loss recovery system.

Version 1.2 manual path entry passed 35 format checks, including quotes, Unicode,
UNC paths, duplicates, invalid lines and ambiguous dot/space components. The
native edit box and its accessible controls were inspected. No file operation
was started during this check. Physical NVDA speech was not verified.

Compiled with the installed Windows .NET Framework compiler. Native-control
accessibility tree and window layout inspected. 21 isolated engine assertions
passed for copies/hashes, Unicode, collisions, empty directories, source/output
overlap rejection, duplicate targets, same-volume moves, locks, verified source
deletion and cancellation before copy. BITS enumeration ran read-only with no
active jobs. Independent source review completed. Cross-volume end-to-end,
provider-specific cloud hydration, full Internet saturation and physical NVDA
announcements have not been verified. The delete controller passed 25 read-only
planning and COM checks. Live Recycle Bin and cancellation flows remain untested.
No personal files were transferred or deleted during these tests.

OFFICIAL REFERENCES
https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-copyfileexw
https://learn.microsoft.com/en-us/windows/win32/api/bits/ne-bits-bg_job_priority
https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-ifileoperation
https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags
https://help.sync.com/hc/en-us/articles/38973855303571-Troubleshooting-slow-upload-and-download-speeds
https://help.sync.com/hc/en-us/articles/38275609668371-The-Sync-desktop-application-Windows-CloudFiles/
https://help.dropbox.com/installs/bandwidth

MIT License

Copyright (c) 2026 bashue1984

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
