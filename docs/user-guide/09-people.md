# 9. People and facial recognition

![People and facial recognition in the installed PhotoArchive Engineering RC 2](images/09-people/screen.png)

*RC 2 replacement illustrations were captured from the installed evaluation build at its default window size. Authorised disposable fixture information is shown. Earlier illustrations retain their RC 1 baseline.*

PhotoArchive can suggest faces that may belong to the same person. You supply and confirm the names. **Recurring people** contains candidate groups. **Named people** contains the people you have reviewed.

1. Configure the supplied YuNet and SFace components if you want face suggestions.
2. Use **Process folder** for a small source and select the available face-related operations. Allow them to finish.
3. Open **Recurring people**. Select a candidate group and inspect its photographs or face instances.
4. Choose **Review / name selected candidate group or face** to review the selection in Named people.
5. Choose an existing person or create one with **Person name** and **Create person**. Select the intended face entries, then use **Confirm selected faces**.
6. For a mistaken association, select the affected entry and review the reject/remove options. Replacing a previous human decision requires explicit confirmation.

**What to expect** — confirmed associations become available to person search. Creating a person's name alone does not identify every photograph of that person. Inspect a whole group before confirming it together.

Face suggestions can confuse relatives, miss faces, or group different people. Start by confirming individual clear examples. A face embedding is numerical comparison data used locally to suggest matches. It stays private in the catalogue. Confirmed names are published only when you deliberately include them in a publication plan.

The screenshot shows the genuine recurring-person review screen using existing fixture evidence. RC 2 corrects the association retrieval error observed in RC 1. Opening Named people and browsing associations no longer raises that SQL error. Existing identity decisions are retained. No new recognition run was performed for this tutorial.

[Previous](08-duplicates.md) · [Contents](README.md) · [Next](10-places.md)

![Additional installed RC 1 view](images/rc2/09-people/people.png)
