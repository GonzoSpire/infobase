# The recorder is declared by the register, and stays one id

A register subordinate to a recorder has a `recorder` column, a `uuid`, and it took any id: the application stored the document behind it itself. With the documents the recorder refers to a stored document. In 1C:Enterprise a register lists the document kinds which may write it, and its `Регистратор` is a composite type of their references. Here the register declares its recorders in its attribute, `Recorders`, as that list does, and the column stays one `uuid`: the kind of the document behind an id is not stored. The composite reference of a requisite, which #11 set aside for the documents, stays set aside.

## Considered Options

- The register declares its recorders, and the column stays one `uuid` (chosen): the list of the register is what the library needs to check a recorder, to take the movements of a document away and to answer where a document is a recorder. No column is added to a table which exists, no discriminator, and no statement of a register changes. A set of a register which declares its recorders is refused, where the store checks references, when its recorder is no stored document of a declared kind; a register which declares none takes any id, as before. The kind behind an id is the application's to know: a reader answers `Recorder` as a `Guid`, and the application reads the document by its kind.
- A composite reference type, as the composite type of 1C:Enterprise: `Ref<Sale, Receipt>`, an id and its kind, for the recorder, for a requisite and for a dimension. It would answer which kind a recorder is, as 1C:Enterprise does. But it is a column of the kind in every table which holds one, with the mapping, the conditions, the check and a migration for each: a change of its own. The recorder needs the list of the kinds first, and the list alone lets the library do all it does with the recorder.
- One kind per register: the simplest to check, and the kind behind an id would be known. But an accumulation register is written by several kinds as a rule, a stock by a receipt, a sale and a return.
- The declaration on the document kind, the registers it posts to: the attributes of a register would stay as they were, and a new kind would touch no register. But the write of a set consults the declarations of the documents to check its recorder anyway, and the register is where 1C:Enterprise keeps the list.
- The recorder checked always, as the parent and the owner of an element are: it is the structure of the register. But a store whose records were written with the ids of documents of its own must go on writing them, as it went on writing references before they were typed, by `ADR-0007`: a register which declares its recorders is checked where the store checks references, and one which declares none is not.
- A recorder which is a reference on the record class, `Ref<Sale> Recorder` overridden in the record class: the type would say the kind. But `Recorder` is a standard property of the base class, and a register of several kinds has no one type for it.

## Consequences

- `Recorders` on `[InformationRegister]` and `[AccumulationRegister]` names the document classes which may write the register. The model refuses one which is not a document kind of the store and sets `RegisterDefinition.Recorders`; the registers which declare a kind are the registers of the document kind, which a posting, an unposting, a delete and a deletion mark go through one by one.
- `RegisterSet<T>.Recorder` and `InformationRecord.Recorder` stay a `Guid?`, and a document converts to it implicitly: `Recorder = sale`.
- With the check of references on, a set of a register which declares its recorders is refused, before anything is written, when its recorder names no stored document of a declared kind. With the check off a recorder is a `Guid` as before.
- A posting gives the document for the recorder of its sets itself, and the row of the document is written before its movements: a posted document is always stored behind its recorder.
- The kind of the document behind a recorder is neither stored nor answered. It is a difference from 1C:Enterprise, in "Differences from 1C" of the README.
- A register which declares no recorders is what it was, and the stores and the tests which write a recorder of their own go on as before.
- The folders of the other areas change where they take what every area shares, and their statements stay as they were: the attributes of a register carry `Recorders`, a reference is resolved to a catalog or to a document kind, and the write of a set is split into its preparation and its writing for a posting.

## Sources

- v8.1c.ru, [Регистр накопления](https://v8.1c.ru/platforma/registr-nakopleniya): «каждая запись регистра связана с определенным документом — регистратором, номером строки этого документа, и датой — периодом».
- 1C:ИТС, [the types of the applied objects](https://its.1c.ru/db/content/metod8dev/src/platform81/transitq/applied%20objects/i8102465.htm): a reference to a document is typed by its kind, `ДокументСсылка.Счет` and `ДокументСсылка.Накладная`, so that a field which names a document of any of several kinds is a composite type of them.
- That the `Регистратор` of a record is such a composite type was said from memory and confirmed by the owner in the review of #49: a register is written by documents of several kinds, so its recorder names any of them.
