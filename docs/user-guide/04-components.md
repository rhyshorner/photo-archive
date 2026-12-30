# 4. Optional components and AI

Essential setup needs no AI models. Start with ordinary discovery and filename searching. Optional components add metadata extraction, visual search, text recognition, face suggestions and richer geography.

Open **Components** from the sidebar. **Guided setup** opens the first-run steps. Choose **Finish later** to resume a folder list and capability choices. The review lists the folders and shows whether subfolders are included. Choosing an optional feature checks its prerequisites. Start analysis separately in **Process photographs**.

Choose **Use installed** to reference a validated installation in place. **Check and use** verifies a discovered map pack or runs an approved ExifTool version check. In RC4, **Choose location** selects your own installation. **Advanced configuration** opens the detailed settings. On RC4, save changes and reopen the workspace to activate new providers. A launch setting takes precedence over saved values. Use **Check again** if an external installation becomes unavailable.

**Phase 14B development desktop** · Choose **Configure verified tools** to select the checked installations together. Tools needing separate approval stay unselected. **Component details** includes the file or folder picker, technical information and notices. Guided setup saves and activates verified choices on completion. On the main Components page, choose **Activate saved tools** once Jobs is idle. If a check fails, correct the files and choose **Check again**. Processing remains separate.

**Read text inside photographs** uses the included reader and the approved English data. Select **Import English data** to copy an existing `eng.traineddata` into this workspace, or select the folder to use it in place. When no reusable installation is found, **Download English data** displays the exact source, size, licence and digest before asking for permission. You can transfer the same [English data](https://github.com/tesseract-ocr/tessdata_fast/tree/87416418657359cb625c412a48b6e1d6d41c29bd) from another machine. The offline import runs the same checks.

Visual search needs the approved CLIP folder with its models and vocabulary. Recurring faces need both the approved YuNet and SFace files. Maps need prepared data packs. For descriptions, start your approved local Ollama service with cloud disabled and a supported Qwen3-VL model. PhotoArchive checks the existing service and store. Keep face files and reviewed identity data private.

1. Open **Components**, then **Advanced configuration** for the **Local components** tab.
2. Ask your supplier which approved components are already installed. Use the labelled **Browse** buttons to select the supplied files or folders.
3. Read the status beneath each component. **Not configured** means you can choose an optional installed component. **Configured but unavailable** means its path needs attention. **Available and ready** means the running application can use it. Check each saved path in Components.
4. Select **Save workspace settings**, then **Go to Components** and **Activate saved tools**. On RC4, use **Reopen workspace to apply components**.
5. Open **Process photographs** and enable only the feature you want to try on a small source.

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
