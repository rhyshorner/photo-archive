# Phase 15 issue migration

The [master checklist](phase-15-master-checklist.md) records 384 of 412 verified. All 28 IDs below retain **Open · 15E**. These 14 proposed issues are a migration guide. Follow the [findings workflow](findings-management.md) for each group. Search all IDs and symptoms before creating or updating an issue. Confirm the saved number and link, then link each original ID in the master checklist. Use GitHub for live status.

Use each heading as the title and apply its labels plus `release: RC6`. Record package source `994ba686dbc001bcd5b117cd16738409496ca49f`. The priority reflects the highest impact in the group. Each bullet is an independent acceptance criterion and specifies the evidence still needed. Keep private evidence local. Link any resulting defects separately. Record owner decisions where needed and keep unsupported criteria open.

The two coverage gaps require engineering work even if the owner trial succeeds. The final qualification issue depends on individual results from the preceding groups.

## Trace the 590 unsuccessful visual analysis results

Investigation · `investigation` · `P1` · `area: analysis` · `awaiting verification` · `awaiting owner`

- **15A-001** Reconcile the 590 reported results by revision and operation against shared decoder gates and independent worker paths. Identify overlaps and explicitly count unmatched cases.
- **15A-002** Reproduce each observed failure class on synthetic inputs. Attribute causes from diagnostics, separating resolution limits from other causes and accounting for unverified cases.

## Diagnose the 124 unsuccessful OCR results

Investigation · `investigation` · `P1` · `area: analysis` · `awaiting verification` · `awaiting owner`

- **15A-022** Obtain per-input outcomes and provider diagnostics for the 124 results. Document compatibility limits and unresolved cases. Reproduce confirmed faults synthetically and verify corrections with local English OCR.

## Expose per-photograph outcomes and per-feature coverage

Engineering gap · `usability` · `P1` · `area: analysis` · `awaiting verification`

- **15A-028** Implement per-operation attribution of success, failure, unsupported, skipped and unprocessed states, including upstream skips. Verify all five on synthetic photographs across cursor boundaries and identify missing work.
- **15A-037** Complete the coverage display for every feature. Reconcile current, missing and unlinked upstream counts against known inputs, including work before and after the cursor.

## Trace zero geographic enrichment results and location suggestions

Investigation · `investigation` · `P2` · `area: locations` · `awaiting verification` · `awaiting owner`

- **15A-039** Trace eligibility, pack availability and lookup outcomes for the zero-result run. Account for exclusions and failures separately and identify any missing evidence.
- **15A-040** Check temporal evidence on the affected revisions. Account for absent, insufficient or conflicting evidence and explain the zero suggestions independently of enrichment.

## Assess fragmentation across 45 suggested people groups

Investigation · `investigation` · `P2` · `area: people` · `awaiting verification` · `awaiting owner`

- **15A-053** Compare the 45 groups locally with labelled reference identities. Quantify splits and unknowns and check chains, ambiguous candidates and incremental grouping against synthetic cases.

## Verify local AI startup from a stopped service

External qualification · `investigation` · `P2` · `area: setup` · `awaiting verification`

- **15B-045** In an isolated installed desktop session with the default-port service stopped, confirm the Start local AI action is prominent and starts the service.
- **15B-048** Observe the installed progress indicator throughout that startup and verify it reflects launcher progress and the final state.

## Check whether search results explain matches and ranking

Owner acceptance · `usability` · `P2` · `area: search` · `awaiting owner`

- **15D-030** Observe the owner independently interpreting name matches and approximate visual ranking using field evidence and coverage labels. Record comprehension and any confusion.

## Compare component and processing status indicators across themes

External qualification · `investigation` · `P2` · `area: desktop` · `awaiting verification`

- **15B-030** Compare installed component rows in light and dark themes. Verify consistent green, amber, red, blue and grey indicators for the documented states.
- **15D-048** Compare each processing operation across states and themes. Verify colour, icon and label consistency and readable contrast.

## Measure checking animation and reduced motion

External qualification · `investigation` · `P2` · `area: desktop` · `awaiting verification`

- **15D-049** Observe a sustained background check with motion enabled. Verify the spinner animates while checking and stops when the check ends.
- **15D-059** Repeat under controlled Windows reduced-motion settings. Verify the interface respects the preference and still conveys checking status.

## Assess rendered text and disabled controls for readability

External qualification · `usability` · `P2` · `area: desktop` · `awaiting verification`

- **15D-128** Measure rendered text contrast across controls in both themes, including narrow dark placeholders. Record results against the applicable contrast criteria and resolve failures.
- **15D-129** Check disabled labels in event, identity and recovery windows across scaling and accessibility settings. Verify text remains legible and disabled actions distinguishable.

## Review primary actions, spacing and text density in specialist workflows

Owner acceptance · `usability` · `P3` · `area: desktop` · `awaiting owner`

- **15D-130** Compare gallery search and specialist save actions. Confirm the intended primary action is visually clear and consistently styled in each dialog.
- **15D-132** Inspect dense specialist forms at constrained sizes. Verify headings, controls and content remain clearly spaced and grouped.
- **15D-134** Review settings and short face-review lists. Confirm unnecessary gaps above bottom actions are resolved.
- **15D-135** Trial specialist screens including expanded recovery evidence. Confirm the owner can find essential information without excessive reading.

## Verify keyboard traversal, focus and accessible names

External qualification · `investigation` · `P2` · `area: desktop` · `awaiting verification`

- **15D-138** Traverse specialist workflows using only the keyboard. Verify logical order, access to actions and return navigation without traps.
- **15D-139** Check visible focus at each step across specialist screens, including focus after dialogs close.
- **15E-035** Record full traversal and focus results and verify accessible control names against the intended actions across those workflows.

## Verify location confirmation and spoken completion feedback

External qualification · `investigation` · `P1` · `area: desktop` · `awaiting verification`

- **15D-141** Exercise location decisions on the installed desktop. Verify explicit confirmation consistent with identity, publication and recovery flows.
- **15D-142** Use Narrator to verify saved and completed feedback is announced at the correct point in the workflow.

## Reconcile Phase 14 journeys and Phase 15 correction evidence

External qualification · `investigation` · `P1` · `area: qualification` · `awaiting verification`

- **15D-144** Run the outstanding Phase 14 specialist and usability journeys. Document each earlier correction and any regression against the prior baseline.
- **15E-004** Reconcile every agreed correction and minor refinement with its evidence. Link every open A–D ID to its individual result, including owner decisions where required. Complete only when every check is supported.
