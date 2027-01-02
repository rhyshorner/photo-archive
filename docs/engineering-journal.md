# PhotoArchive engineering journal

## January 2027 · Recovering Samsung photographs after RC6

[Issue #23](https://github.com/rhyshorner/photo-archive/issues/23) began with a striking result. Five analysis operations could use only one of 1,245 photographs. Discovery and binary hashing still reached every file. That pointed to the image preparation step shared by the workers. Earlier reports about [visual analysis](https://github.com/rhyshorner/photo-archive/issues/1), [OCR](https://github.com/rhyshorner/photo-archive/issues/2), [processing outcomes](https://github.com/rhyshorner/photo-archive/issues/3) and [face grouping](https://github.com/rhyshorner/photo-archive/issues/5) had their own acceptance criteria.

The first correction, [6628afe](https://github.com/rhyshorner/photo-archive/commit/6628afe), handled a narrow motion-photo format. It passed synthetic tests and recovered no additional files in the trial. A [read-only diagnostic](https://github.com/rhyshorner/photo-archive/commit/970492b) compared retained decoders on identical bytes. It matched every copy to the attempted revision using SHA-256 and an isolated SQLite snapshot. That made the [Phase 16C comparison](https://github.com/rhyshorner/photo-archive/commit/b1b37b2) reproducible.

All 1,242 rejected JPEGs had a complete primary image followed by Samsung SEF version 107 data. Most contained short metadata records. Fifteen carried video, and three held a second JPEG and depth data. The two remaining refusals were PNGs with consistent sRGB and gamma declarations.

The [correction](https://github.com/rhyshorner/photo-archive/commit/3b87736) checks the whole trailer before passing the primary image to the codec. It validates each known entry, accounts for every byte and checks motion boundaries against both the directory and the video boxes. The three auxiliary-image cases remain excluded. The same change permits the verified PNG colour combination and versions the decoder protocol so the catalogue can distinguish earlier results.

| Preparation policy | RC5 | RC6 | Phase 16D |
|---|---:|---:|---:|
| Analysis | 655 / 1,245 | 1 / 1,245 | 1,242 / 1,245 |
| OCR | 1,224 / 1,245 | 1 / 1,245 | 1,242 / 1,245 |

The recovery was **1,241 inputs per policy**. Comparable pixel hashes, dimensions and orientations matched. The photographs and the source catalogue retained their hashes.

The architectural lesson was to keep format qualification in one place and give each worker its own outcome. Decoding a photograph safely is a prerequisite for inference. A valid OCR result can contain no text, and a successful face check can find no faces. A review decision belongs to the person who made it and needs to survive a retry.

### Installed validation

The Windows x64 package from `3b87736` and its installation matched all 188 manifest entries. The desktop used JPEG-v3 and offered 1,244 linked retries. On an isolated copy of the RC6 catalogue, the visual retry produced 1,241 new fingerprints and three unsupported outcomes. The one earlier success stayed outside the retry set. A normal refresh brought it onto the new protocol. Similarity searches returned matches for five tested anchors.

The inference sample covered eight earlier failures. All five supported inputs yielded reviewable descriptions, semantic vectors and searchable OCR text. Face detection found five instances, four of which supported comparison. The other three photographs appeared in the affected list with an explanation of the extra JPEG data. A non-forced pass reused compatible work, and a synthetic review decision survived reopening the catalogue.

One [coverage discrepancy](https://github.com/rhyshorner/photo-archive/issues/3#issuecomment-8295035918) remains. Face comparison recorded nine outcomes against eight retry targets. The extra outcome concerned an older detection profile. A normal refresh restored its eight embeddings. The cause of the extra attempt remains open.

The installed checks establish preparation coverage, full visual retry and representative inference. They leave the full inference run, result quality and owner acceptance to manual testing.
