# Binary format research

## Evidence rules

- Record the exact source file, game version, file size, and cryptographic hash for each sample.
- Separate observed facts from hypotheses.
- Do not assign semantics to fields until supported by reproducible evidence.
- Preserve originals; analysis is read-only.

## Current status

The archive listing confirms map-sector files exist. The first extracted sector has now been inspected at the byte level. The observations below are tied to the local sample `sec+0000+0000` from the installed `base_map.scs` archive.

## Sample provenance

- Source archive: ETS2 `base_map.scs`
- Archive format: HashFS v2
- Archive listing: 2,196 entries (2,177 files, 19 directory listings)
- Extracted map root: `/map/europe.mbd`
- Extracted sector set: `/map/europe/`
- Extracted files: 1,411 (1 map root file + 282 sectors × 5 files)
- Sample sector: `sec+0000+0000`
- SHA-256 hashes for the six local sample files are recorded below.

## Confirmed common header

The following files begin with the same 16-byte header:

- `.mbd`
- `.base`
- `.data`
- `.aux`
- `.snd`

The header is documented as:

| Offset | Type | Field | Observed value |
|---:|---|---|---|
| 0x00 | u32 | `core_map_version` | 907 (`8B 03 00 00`, little-endian) |
| 0x04 | token (8 bytes) | `game_id` | raw bytes `61 04 75 00 00 00 00 00`; little-endian value `0x0000000000750461`; decoded value `euro2` |
| 0x0C | u32 | `game_map_version` | 3 |

This matches the community format documentation for map format version 907. The token is a packed Prism token, not a plain ASCII string. Its base-38 alphabet is `\0`, digits `0-9`, letters `a-z`, and `_`. The observed 64-bit little-endian value decodes to `euro2` using the algorithm implemented in TruckLib.Core's `Token.cs`.

The `.desc` file is an exception: it does not contain this common header.

## Observations: sector sec+0000+0000

All sizes below were read from the user's local extraction. Counts are inferred from the documented file structures and match the observed little-endian values.

| File | Size (bytes) | Observed field after header / at start |
|---|---:|---|
| `.base` | 55,216 | u32 item_count = 219 (`DB 00 00 00`) |
| `.aux` | 386,015 | u32 item_count = 1,684 (`94 06 00 00`) |
| `.snd` | 2,928 | u32 item_count = 20 (`14 00 00 00`) |
| `.data` | 220,862 | First 8 bytes after header look like a UID; this file is documented as repeated UID + item-specific payload records ending at an EOF marker. |
| `.desc` | 40 | First u32 is sector description version 3 (`03 00 00 00`); no common header. |

Additional byte-level observation:

- In `.base`, offset 0x10 contains the item count (219).
- The first item begins at offset 0x14. Its first u32 is 8.
- The documented item-ID table maps type 8 to Cut Plane, type 2 to Buildings, and type 21 to Sound.
- The first item in `.base` is therefore a Cut Plane. Its documented payload is a u32 node count followed by that many u64 node UIDs.
- The Cut Plane decoder validated a node count of 2, the two UIDs, and item type ID 3 at the next item boundary (offset `0x61`).
- Type 3 is Road. Its fixed base record is 269 bytes including the 57-byte common item prefix. The routing-relevant fields are the road type token, two node UIDs, and cached length.
- The Road serializer writes its two node UIDs after the fixed road flags, token fields, railing fields, and road-height offsets. In the 269-byte record, the backward/forward node UIDs begin at relative offsets 249 and 257, and cached length is at offset 265.
- These type labels and payload semantics come from unofficial reverse-engineered documentation and an independent open-source serializer implementation, not an official SCS specification.

## Sample SHA-256 hashes

The following hashes were calculated locally from the extracted sample on 2026-12-14. They are provenance checks for this exact installed game build and sector, not universal constants.

| File | Size (bytes) | SHA-256 |
|---|---:|---|
| `sec+0000+0000.base` | 55,216 | `961A1889651819445A8FFBA6AB9006FEDC79F838B8C0C43C0BE0DBD656436A28` |
| `sec+0000+0000.data` | 220,862 | `D9BC74376E6EBC83579C89135C13BFA1D3AE6B0B808AB4DBE8E198D5B61B8C43` |
| `sec+0000+0000.aux` | 386,015 | `BEC1FCAD95FB55F3A941199D475084488E572664DC1B8DD06CD347CA98286590` |
| `sec+0000+0000.desc` | 40 | `8C348EB1B3EA159AB3EC2604B5547684D085B81BA37100477E3F32981DCF3E4E` |
| `sec+0000+0000.snd` | 2,928 | `8AD79F1F4A60D96FE30E1A1FDC437B9F07F0F768294C0889B6350AB6A1E0A58C` |
| `europe.mbd` | 69 | `C1BAE9D2CE06B37F19A5B2607A04D2BA073862ABD1DDCC0C2C3C32E4C949EED6` |

## File roles from format documentation

The current community format notes describe:

- `.base`, `.aux`, and `.snd`: each contains item and node data; the structure is shared, but item types differ.
- `.data`: extra payloads for Road and Prefab items.
- `.desc`: sector-level metadata.
- `.mbd`: root map metadata such as scale and preview start placement.

The SCS Modding Wiki independently confirms that maps are split into sectors and that sector files are binary. Its tutorial describes sectors as 4,000 × 4,000 metres.

## Parser implementation status

- A defensive common-header reader is implemented in `src/ets2_maplab/parser/header.py`.
- It reads exactly 16 bytes, decodes the 8-byte game token as a base-38 Prism token, and reports the two version fields.
- The CLI exposes this as `python -m ets2_maplab header <path>`.
- A bounded item-prefix reader reads the item count and common prefix of the first `.base`, `.aux`, or `.snd` entry: item type ID, UID, five k-DOP minimums, five maximums, flags, and view distance.
- The item-prefix reader reads only 77 bytes, validates the declared item count against the file size using the minimum common-prefix length, and deliberately does not skip variable-length item-specific payloads.
- The CLI exposes it as `python -m ets2_maplab item-prefix <path>`.
- A Cut Plane decoder parses the first type-8 item payload: item flags, node count, node UID array, and the offset/type ID of the following item when available. The CLI exposes it as `python -m ets2_maplab cut-plane <path-to-base>`.
- A bounded Road decoder parses the fixed 269-byte base record immediately following the first Cut Plane. It reports the Road UID, road-type token, backward/forward node UIDs, cached length, and next item boundary/type. It does not parse the Road .data payload.
- The CLI exposes it as `python -m ets2_maplab road-after-cut-plane <path-to-base>`.
- A strict Base walker is implemented in `src/ets2_maplab/parser/base.py`. It registers boundary readers for all 35 item IDs in the referenced TruckLib serializer factory, including variable-length arrays, length-prefixed strings, nested Compound items, Terrain blocks, and action/override records.
- The walker calculates every item start/end offset, reads the 56-byte Node array, and validates that the visibility-area child UID list ends exactly at EOF. Unknown IDs, malformed counts, truncated fields, duplicate UIDs, or trailing bytes stop parsing with a diagnostic.
- The inventory reports a frequency for every registered item type, including zero-count types. No real frequency table is recorded here yet because the new full walker still needs to be run against the user's local sector.
- A Road graph builder creates directed edges from each Road's backward Node to its forward Node, with cached length and road type. It reports unresolved Node references and mismatched backward/forward item links as diagnostics.
- The parser treats the quaternion's on-disk order as WXYZ and Node positions as signed fixed-point coordinates divided by 256.
- The CLI exposes the full analysis as `python -m ets2_maplab base-analyze <path-to-base>`; add `--json` for JSON output.
- This is a boundary walker based on a reverse-engineered open-source serializer implementation, not a fully verified official SCS parser. Each type layout must be checked against the exact local game build. Road/Prefab `.data` payloads remain unparsed.

## Next investigation

1. Run `base-analyze` against the real `sec+0000+0000.base` file and inspect the first unsupported or malformed layout, if any.
2. Confirm that all 219 declared items are consumed and the Node section starts at the reported offset.
3. Confirm the declared Node count, 56-byte Node records, child UID list and exact EOF alignment.
4. Review the real per-type frequency table and Road graph diagnostics. Do not treat unresolved Node links as valid edges.
5. Cross-check the Road endpoint UIDs with the Node records and review the directional item links.
6. Keep `.data` parsing separate because its record stream differs from the item-count layout.

The per-type boundary notes are maintained in [ITEM_SERIALIZER_COVERAGE.md](ITEM_SERIALIZER_COVERAGE.md).

## References

- SCS Modding Wiki, [Saving, Loading, Sectors, and Files](https://modding.scssoft.com/wiki/Tutorials/Map_Editor/Introduction_to_the_Map_Editor/Saving%2C_Loading%2C_Sectors%2C_and_Files).
- Unofficial community research, [map-docs](https://github.com/sk-zk/map-docs/wiki), updated for map format version 907. The project explicitly warns that its reverse-engineered documentation may contain errors or omissions.
- Unofficial community research, [Header](https://github.com/sk-zk/map-docs/wiki/Header), [base, aux and snd](https://github.com/sk-zk/map-docs/wiki/base,-aux-and-snd), [data](https://github.com/sk-zk/map-docs/wiki/data), [desc](https://github.com/sk-zk/map-docs/wiki/desc), [k-DOP item](https://github.com/sk-zk/map-docs/wiki/k-DOP-item), and [Node](https://github.com/sk-zk/map-docs/wiki/Node).
- Unofficial community research, [Item type IDs](https://github.com/sk-zk/map-docs/wiki/Item-type-IDs) and [Token](https://github.com/sk-zk/map-docs/wiki/Token).
- Reference token implementation, [TruckLib.Core Token.cs](https://github.com/sk-zk/TruckLib.Core/blob/master/TruckLib.Core/Token.cs).
- Independent Road serializer, [TruckLib RoadSerializer.cs](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/Serialization/RoadSerializer.cs).
- Road item format: [Road](https://github.com/sk-zk/map-docs/wiki/Road) and [Polyline item](https://github.com/sk-zk/map-docs/wiki/Polyline-item).
- Independent serializer registry and item deserializers: [TruckLib ScsMap serializers](https://github.com/sk-zk/TruckLib/tree/master/TruckLib/ScsMap/Serialization) and [MapItemSerializerFactory](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/Serialization/MapItemSerializerFactory.cs).
- SCS binary string and quaternion helpers: [TruckLib.Core IOExtensions.cs](https://github.com/sk-zk/TruckLib.Core/blob/master/TruckLib.Core/IOExtensions.cs).
- Node binary layout: [TruckLib Node.cs](https://github.com/sk-zk/TruckLib/blob/master/TruckLib/ScsMap/Node.cs).

