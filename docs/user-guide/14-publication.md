# 14. Publish XMP and embedded metadata

![Publish XMP and embedded metadata in the installed PhotoArchive Engineering RC 2](images/rc2/14-publication/screen.png)

*RC 2 replacement illustrations were captured from the installed evaluation build at its default window size. Authorised disposable fixture information is shown. Earlier illustrations retain their RC 1 baseline.*

Publication writes selected confirmed descriptions into a portable form. An **XMP sidecar** sits beside the photograph. Embedded XMP is stored inside a JPEG or a separate JPEG copy. Keep a backup before publishing.

1. Review and confirm the photograph's text as described in chapter 13.
2. Choose **Publish metadata** in the inspector or under **More actions** in the gallery. Check the separate backup location or choose another with **Choose backup folder**.
3. Tick only the fields you want to share. Confirmed people and event names require separate choices. Names already in reviewed text can still appear in the published file. Read the actual text even when both options are off. The advisory check can miss names.
4. Start with **Separate metadata file (XMP)**. Choose **Preview changes** and check every source, output and backup path. Review existing values and any conflict replacements. Use **Show exact checksums and XMP packet** for technical details.
5. Tick **I approve this exact plan, backup and destinations**, then choose **Execute approved plan**. Changing the settings requires a fresh preview and approval.
6. Wait for verification. Inspect the result and retain the backup and history.

**What to expect** — a compatible sidecar is created or merged, while image bytes are retained. Supported companion profiles cover JPEG, PNG, TIFF, WebP and DNG with matching extensions and unambiguous compatible metadata on supported local storage. An unsupported file produces a refusal or explanation.

For a separate JPEG with descriptions inside it, choose **New JPEG copy with embedded metadata** and a separate copy destination. Some ordinary JPEGs can expand their XMP packet in this copy route. A packet is the block containing the XMP text.

**Update original JPEG metadata** changes the original. The preview checks eligibility, including sufficient space in the existing packet. Choose a verified separate copy or compatible sidecar if the update is refused.

Publication controls were inspected during tutorial preparation. No photograph or sidecar was written for these screenshots.

[Previous](13-review.md) · [Contents](README.md) · [Next](15-organisation.md)
