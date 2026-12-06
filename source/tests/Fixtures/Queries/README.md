# Default queries

`default-queries-2.16.json` pins the query every profile sends for the fixture items. The refine test (`--refine`, check Q)
compares them with what the code builds, so a change of the default search cannot happen unnoticed. `--query-golden`
writes the file.

Changed on purpose in 2.18.2: `storm-circle-advanced-ru.reconstructed` / Quick and Broad. 2.16.0 did not recognise the
Russian line "к сопротивлению всем стихиям" as a resistance, so the Russian ring was searched by single resistance lines
and found nothing, while the same ring in English was searched by the resistance sum. Both now send the English query.
Every other entry is byte for byte what 2.16.0 sent.
