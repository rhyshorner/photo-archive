# 4. Optional components and AI

![Optional components and AI in the installed PhotoArchive Engineering RC 2](images/rc2/04-components/screen.png)

*RC 2 replacement illustrations were captured from the installed evaluation build at its default window size. Authorised disposable fixture information is shown. Earlier illustrations retain their RC 1 baseline.*

Essential setup needs no AI models. Start with ordinary discovery and filename searching. Optional components add metadata extraction, visual search, text recognition, face suggestions and richer geography.

1. Open **Settings**, then **Local components**.
2. Ask your supplier which approved components are already installed. Use the labelled **Browse** buttons to select the supplied files or folders.
3. Read the status beneath each component. **Not configured** means you can choose an optional installed component. **Configured but unavailable** means its path needs attention. **Available and ready** means the running application can use it. A newly selected path needs saving and reopening before activation. Some tools report unconfirmed readiness until they are checked after reopening.
4. Select **Save workspace settings**, then **Reopen workspace to apply components**.
5. Open **Process folder** and enable only the feature you want to try on a small source.

**What to expect** — installed components make their related processing options available. Saving a path alone does not process existing photographs. Open **Jobs** to check processing separately. Not started requires processing, Completed means that stage finished, and Failed requires reading its message before retrying. Warnings and limited information need review.

| Component label | What it adds |
| --- | --- |
| Read existing photograph metadata (ExifTool) | Reads camera and other existing metadata. |
| Visual meaning search and similarity (CLIP) | Supports searching by visual meaning. |
| Recognise visible text (OCR) | Reads printed words in pictures. OCR means optical character recognition. |
| Detect face regions locally (YuNet) | Suggests where faces appear in photographs. |
| Suggest recurring faces for human review (SFace) | Compares faces for recurring-person suggestions. |
| Offline country and regional place names / Optional detailed Australian place names | Adds geographic names and regional context. |

These files are supplied separately from PhotoArchive. This tutorial uses existing approved local resources and does not include download instructions. In Simple mode, a message about a **launch setting** means the supplier controls that component. Advanced and Developer modes call this an **environment override**. If you see that message, a launch configuration is taking precedence over your saved setting. Ask the supplier to resolve it.

AI suggestions can be inaccurate, especially for names, dates and locations. Check them yourself. Local visual descriptions additionally need an approved running local provider and model. Ask your supplier to configure that provider. Training, downloading models and provider installation are outside this tutorial.

[Previous](03-workspaces.md) · [Contents](README.md) · [Next](05-processing.md)
