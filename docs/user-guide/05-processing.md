# 5. Process your photographs

Processing builds the information that search and review use. **Discovery** finds new and changed image files. Later operations read metadata or add optional suggestions.

1. In the sidebar, select **Process photographs**.
2. Choose a registered folder. Use **Subfolder…** to narrow the selection. One plan covers one registered source. A new plan normally starts with the last completed discovery scope. Check the folder, subfolder setting and known count. **Match discovery scope** restores that folder and subfolder choice. The known count can change during discovery.
3. Tick **Include subfolders** only if you want the folders beneath that selection included.
4. The first plan uses your setup choices. Selecting every feature defaults to **All features**. Later plans remember your chosen preset and custom operations. Choose **Minimal** for discovery and camera information, **Recommended** for duplicate checks and configured search tools, or **All features** for all operations. Use **Custom** or expand **Choose individual operations** to change the selection.
5. Check the scope, required steps and component status. If a tool is missing, open **Components** or choose **Use available operations** and review the included and omitted steps. Choose **Accept and start reduced plan** only if the omissions are acceptable. **Prepare processing** rechecks the full request and can activate previously saved, verified tools while idle. Check the plan before starting. When there are no saved places, matching is skipped and Jobs records the reason. Add places later and run matching again. For discovery without ExifTool, choose **Use available operations** and check that discovery remains.
6. Select **Start processing**. Open **All photographs** to browse while the job runs. Return to **Jobs** for elapsed time and operation progress. Select **View results** to expand the completed operations. A remaining time appears only with enough recent measurable progress.

**What to expect** — new catalogue entries become available while processing continues. Metadata and optional search features appear after their relevant stages complete. **Jobs** separates operations from photographs. One photo can produce several faces or contribute to a group. Completion means the work ended. Check earlier warnings even when the final operation succeeded.

The linked results summary counts each photo once across operations that saved a photo reference. Mixed means at least one success and one issue. The summary excludes work without a link, including metadata reading and some reused results. **View affected photographs** shows matching revisions. An operation with a saved position shows how many currently eligible photographs fall before or at that position and how many follow it. A photograph can be reached and still fail. Discovery, people grouping and event discovery have different units. Their results show entries, faces or events. Skipped work can include reused results, so zero new matches can still leave existing duplicate groups in the library.

**Review retry plan** shows the folder and failed operations. Check access and missing tools first. Returning from Components refreshes readiness. A retry checks the same folder with current settings and can reuse valid work. Unsupported formats and decoding limits can still exclude pictures. Check all prerequisites and explicitly start the plan when ready. Operation times show the local date, time and UTC offset. Capture dates keep the evidence from the photograph.

Try a folder with fewer than 20 copies first. Image analysis can take longer than discovery. Optional operations can use considerable processor time. Leave force/rebuild options off for normal incremental use, where existing valid results are reused.

**Pause** saves your place for **Resume**, including after reopening the workspace. **Cancel processing** stops unfinished work and keeps saved results. If an operation stopped and later steps are waiting, cancel the waiting work before reviewing a retry plan. Brief jobs may finish before you can pause them.

[Previous](04-components.md) · [Contents](README.md) · [Next](06-browsing.md)
