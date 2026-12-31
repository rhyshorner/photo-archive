# 5. Process your photographs

Processing builds the information that search and review use. **Discovery** finds new and changed image files. Later operations read metadata or add optional suggestions.

1. In the sidebar, select **Process photographs**.
2. Choose a registered folder. Use **Subfolder…** to narrow the selection. One plan covers one registered source. Compare its name and full path with the last completed discovery. **Match discovery scope** restores that folder and subfolder choice. The known count can change during discovery.
3. Tick **Include subfolders** only if you want the folders beneath that selection included.
4. Choose **Quick scan** for discovery and camera information, **Recommended** for duplicate checks and configured search tools, or **Comprehensive** for all operations. Use **Custom** to choose individual operations.
5. Check the scope, required steps and component status. If a tool is missing, open **Components** or choose **Use available operations** and review the included and omitted steps. Choose **Accept and start reduced plan** only if the omissions are acceptable. **Check again** returns to the complete request. For discovery without ExifTool, choose **Use available operations** and check that discovery remains.
6. Select **Start processing**. Open **All photographs** to browse while the job runs. Return to **Jobs** to see progress and results.

**What to expect** — new catalogue entries become available while processing continues. Metadata and optional search features appear after their relevant stages complete. **Jobs** separates operations from photographs. One photo can produce several faces or contribute to a group. Completion means the work ended. Check earlier warnings even when the final operation succeeded.

The linked results summary counts each photo once across operations that saved a photo reference. Mixed means at least one success and one issue. The summary excludes work without a link, including metadata reading and some reused results. **View affected photographs** shows matching revisions. Skipped work can include reused results, so zero new matches can still leave existing duplicate groups in the library.

**Review retry plan** shows the folder and failed operations. Check access and missing tools first. Returning from Components refreshes readiness. A retry checks the same folder with current settings and can reuse valid work. Unsupported formats and decoding limits can still exclude pictures. Check all prerequisites and explicitly start the plan when ready. Operation times show the local date, time and UTC offset. Capture dates keep the evidence from the photograph.

Try a folder with fewer than 20 copies first. Image analysis can take longer than discovery. Optional operations can use considerable processor time. Leave force/rebuild options off for normal incremental use, where existing valid results are reused.

**Pause** saves your place for **Resume**, including after reopening the workspace. **Cancel processing** stops unfinished work and keeps saved results. If an operation stopped and later steps are waiting, cancel the waiting work before reviewing a retry plan. Brief jobs may finish before you can pause them.

[Previous](04-components.md) · [Contents](README.md) · [Next](06-browsing.md)
