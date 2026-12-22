# Tutorial usability observations for owner review

Observed on 22 December 2026 in the installed Engineering RC 1, using a separate copy of the authorised fixture catalogue. These findings are for subsequent defect review. Application functionality was held at the evaluation baseline throughout tutorial preparation.

| Finding | Observed behaviour and effect | Suggested follow-up |
| --- | --- | --- |
| Installation needs technical assistance | The private package uses a PowerShell installer and requires a separately installed runtime. A beginner cannot follow a conventional graphical installation wizard. | Evaluate an assisted installation journey with an independent beginner. |
| Two settings entry points | The home window includes both a Settings button and a Settings tab. The tutorial directs users to the button that opens Workspace settings. | Check whether the distinction is apparent to a new user. |
| Publication action is below the visible fields | At the captured 1200 × 900 size, Publish shows field and conflict choices, while the sidecar preview action requires scrolling the left panel. Organise also hides original relocation controls below its initial view. | Review action discoverability and scroll cues. See the publication and organisation chapters. |
| Place tools expose specialist language | Saved places opens with “circular WGS84 definitions”, explicit scope and parent/containment wording. Some browse and association controls are below the visible area. | Test whether a beginner can create and browse a place without understanding geodesy or database scope. |
| Named people opens with a generic error | The copied fixture catalogue displayed “Unable to complete the requested action. Refresh and retry; saved decisions are retained.” Names were listed, while the association panel was empty. The first capture used an incorrect window-title selector, which was corrected before this screen was captured. | Reproduce using the isolated tutorial workspace and inspect application evidence privately. The cause and impact on actual identity review remain unverified. See the additional Named people illustration in chapter 9. |
| Selected photograph and status disagree | Review and archive management showed crew-cabin.jpg and its review controls, while the footer still said to choose a photograph in Photo explorer. | Check whether the initial status is updated when opened with an existing selection. |
| Component configuration is technical | The settings form requires knowledge of model file/folder choices and mentions environment overrides. Saving paths still requires reopening and later processing. | Test the distinction between configured, active and processed with a beginner. |
| Date and location gaps need explanation | The fixture gallery shows Date unknown even with visible photographs. Some fixtures lack usable metadata or are intentionally malformed. | Ensure empty values are clearly distinguishable from failed processing in owner acceptance. |

## Capture and verification coverage

All committed illustrations are unaltered captures of actual RC 1 windows at 1200 × 900 pixels, in the light theme. Technical local workspace/component paths may appear in setup and settings. The pictures and names are authorised fixture material. No personal photograph collection was opened.

The tutorial used an isolated workspace under `.artifacts/user-tutorial/workspace`. It opened home, setup, processing, explorer, inspector, recurring people, named people, saved places, map, events, albums, review/publication/organisation and settings. Text search for crew returned three existing fixture photographs. A photograph was selected and inspected. Existing approved component paths were saved in the isolated workspace. The additional explorer illustration shows the initial filter panel, with More filters still collapsed.

Tutorial preparation did not repeat installation, run new optional model inference, create new face/event/place decisions, publish metadata, move originals, interrupt hardware or establish independent accessibility acceptance. Instructions for those actions were checked against RC 1 controls and the existing documented profiles. Their screenshots show forms or existing fixture evidence. The manual Windows folder chooser remains an outstanding verification item. New processing outcomes and recovery successes are not asserted by this tutorial.

The intermittent temporal-location regression failure and successful subsequent verification remain in the existing engineering records. The separate [owner acceptance guide](../release.md) retains physical interruption, constrained-capacity testing and the remaining acceptance requirements. Final programme acceptance, authoritative licensing clearance, trusted signing, commercial clearance and public release approval remain outstanding.

## Defect correction block 1 resolution — 22 December 2026

The historical observations above remain the RC 1 evidence. Engineering RC 2 addresses the following findings.

| Finding | Resolution |
| --- | --- |
| Named people error | Reproduced in the isolated tutorial catalogue and a synthetic regression. IdentityFaces concatenated SQL without separating whitespace, producing SQLite syntax error near the WHERE predicate. The read failed before any review write. Adding the separator restores association retrieval. Regression coverage checks person/photograph retrieval, empty pages, reopening, human correction and existing stale-decision fences. No catalogue migration or identity rewrite is required. |
| Hidden publication and organisation actions | Anchored action selectors expose one clearly selected preview button below the scrolling fields. Existing preview handlers, backups, exact approvals and storage restrictions apply. |
| Selected photograph/status disagreement | Initial footer names the selected photograph and directs the user to review or preview. The no-selection flow continues to direct users to Photo explorer or saved recovery plans. |
| Geographic terminology | Simple mode uses Your saved places, folder and place-group explanations and approximate camera-location wording. Advanced/Developer retain geographic precision. |
| Component feedback | Status separates absent configuration, unavailable paths, pending activation, ready providers and unconfirmed readiness. Jobs and per-photo metadata messages distinguish pending, completed, limited, stale and failed processing. A missing date/location alone is not a failure. |
| Duplicate settings entry points | The summary tab is now Workspace information. The Settings button continues to open configuration. |
| Installation assistance | Installer completion now explains the next launch/setup step and points to help. Script installation and trusted-runtime assistance remain necessary. |

### Installation proposal for owner consideration

A substantial graphical installer remains a separate proposal. A future approved installer could guide prerequisite checking, installation-folder choice, side-by-side versions, verification and launch. Selecting a packaging technology, adding installer dependencies, signing or changing distribution requires owner direction. This block uses the existing manifest-verified PowerShell installation infrastructure.

Independent beginner/assistive-technology acceptance, manual folder-picker verification, actual physical-device interruption and constrained-volume qualification remain open. New readiness wording does not certify model accuracy or upstream redistribution rights. RC 1 and its intermittent temporal test evidence remain in the engineering record.

### Installed RC 2 verification

The installed final RC 2 passed Named people opening and association browsing with no generic retrieval error, photograph search/inspection, matching selection status, preview selector and backup/action visibility at default and reduced management sizes, Simple-mode place/map wording and settings navigation. In Local components, actual controls were exercised through available-and-ready, configured-but-unavailable and not-configured states. These path edits were not saved. Component activation was checked against existing local provider availability, without acquiring or running new models.

Affected chapter illustrations are labelled RC 2 and stored under images/rc2. Earlier RC 1 screenshots remain as historical tutorial evidence. Default window captures and the reduced-size management evidence retain actual rendered dimensions. A corrected automation list-item selector and a longer model-startup wait were needed to finish the native checks. These harness corrections did not change application behaviour.
