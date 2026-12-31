# Findings management

[GitHub Issues](https://github.com/rhyshorner/photo-archive/issues) is the authoritative backlog for defects, usability observations, enhancements, investigations and acceptance findings. Capture every observation, including cosmetic details and small conveniences. Conversations and reports should cite the issue. Use the [Phase 15 baseline](phase-15-master-checklist.md) and [migration mapping](phase-15-issue-mapping.md) to seed the initial backlog.

## RC6 owner sessions

1. Record the task, actual and expected behaviour and known release. Mark unknowns explicitly. For Engineering RC6 the package source is `994ba686dbc001bcd5b117cd16738409496ca49f`.
2. Search open and closed issues by requirement ID, operation and symptom. Add new evidence to a matching issue. Reopen it for a recurrence. Link related but distinct findings.
3. Otherwise [create an issue](https://github.com/rhyshorner/photo-archive/issues/new/choose) with the closest template. Capture first and prioritise afterwards.
4. Read back the issue or new comment on GitHub. Confirm the saved observation, issue number and link. Return both number and link to the owner **before continuing to the next finding**.
5. If saving or confirmation fails, report **unsaved**, keep the observation privately and pause. Search again before retrying in case the first request succeeded. Resume only after confirmation.
6. At session end reconcile every observation against the saved issues. Report numbers and links, explicitly list any unsaved observations and retain those locally until confirmed. Use GitHub for ongoing status.

**Public evidence.** Use sanitised descriptions, synthetic reproductions and non-identifying evidence. Never publish private photographs, face crops, personal names, private catalogue contents, sensitive OCR text, GPS coordinates, personal filesystem paths or credentials. Check titles, comments, attachments, logs and metadata. Keep necessary private evidence in protected local storage and cite only an opaque, non-sensitive reference.

## Classification

- Choose one type. Use `bug` for functional defects, `usability` for usability or quality of life, `enhancement` for new capabilities and `investigation` for diagnosis or outstanding checks.
- Apply one priority based on impact. Reassess as evidence changes.
  - **P0** Critical data-integrity, security or destructive behaviour.
  - **P1** Major functional failure, serious usability obstruction or important workflow unavailable.
  - **P2** Ordinary functional defect, confusing behaviour or material usability improvement.
  - **P3** Minor cosmetic issue, convenience improvement or low-impact refinement.
- Choose the primary area from `area: analysis`, `area: locations`, `area: people`, `area: setup`, `area: search`, `area: desktop` or `area: qualification`. Use `accessibility` for disability barriers where relevant.
- Apply `release: RC6` for affected RC6 findings. Reuse this naming pattern for later affected releases. Record the actual tested and corrected builds in the issue.
- Use `awaiting verification` for engineering or external checks and `awaiting owner` for owner decisions. Both may apply. Remove each when its checks finish. Use `blocked` with the missing prerequisite and next action. Use `deferred` only after explicit owner approval, recording the reason and review point. Keep deferred issues open.

## Implementation through closure

Read the issue and agree testable criteria for each requirement. Investigate the cause, implement the correction and record the issue number in commits and reports. Use neutral references such as `Refs #123` while checks remain. Avoid automatic closure keywords.

Record engineering checks, build, results, limitations and evidence references. Identify any external qualification still needed. Record owner acceptance separately with the decision and tested release, or explain why it is inapplicable. Keep the issue open while any required check remains. Reopen for a failed trial or regression and retain prior evidence.

Close when all criteria have supporting evidence and required owner acceptance is recorded. Link the correcting commits and verified release, and reference the issue in the relevant release record. For duplicates, link the canonical issue and transfer any unique evidence before closing as `duplicate`. No project board is required.
