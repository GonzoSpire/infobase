# The next code is read from the stored ones, not kept in a counter

A catalog can number its elements itself, as in 1C:Enterprise does. An element written into a catalog with `Autonumbering` without a code gets the prefix of the element, `CodePrefix`, and the next number of its code series, in all the digits the code has left after the prefix. The next number is one more than the greatest code stored of that form in that series. It is read inside the transaction of the write, after a lock of the series, so that two writes never take one number. The library keeps no counter and adds no table: the codes stored are the counter.

## Considered Options

- Read from the codes stored, under a lock of the series (chosen): as in 1C:Enterprise, where a new code is the one after the greatest stored with the prefix. It needs no table and no change of the script, so a store that exists numbers from its first write. A transaction that is rolled back gives its number back, as nothing is stored but the element, and a code given by hand moves the numbering past it by itself. The next number is taken under an advisory lock of the series, held until the transaction ends.
- A table of counters, a row per catalog, series and tenant: the next number in one statement, and never one of a deleted element. But it is a table per numbered catalog, with the policy of the tenant, which a store that exists has to seed from the codes it keeps; and it goes out of step with a code changed without the library, unless every write of a code given by hand moves it too.
- A sequence of PostgreSQL: no lock and no waiting. But a sequence knows one catalog alone: no owner, no parent and no tenant. And a transaction that is rolled back leaves a gap in the numbers.
- The number computed in the statement of the write, over the codes stored: one statement less. But a set needs the number of each of its rows above every code given by hand in the set, which takes a window over the place of the row in the set, an ordinal column of the library's own, which `ADR-0003` refused; and a write refused by its checks would still have taken a number.

## Consequences

- A numbered write is three statements: the lock of the series, the greatest code stored, and the write itself. An element with a code given by hand is written as before.
- The lock lives until the transaction ends. In the transaction of the caller it is held as long as the caller keeps it open, and the numbered writes of the same series wait for it: in the whole catalog, under one owner or under one parent, where the root is one series. The scopes of a set are locked in ascending order, so that two sets never wait for each other.
- A numbered write runs in `ReadCommitted` alone, as a write that corrects totals does: under another isolation level the greatest code would be read as of the start of the transaction, not as it stands after the wait for the lock, and it is refused.
- The numbering counts the codes of its own form alone: the prefix and a number in all the remaining digits. A code of another form given by hand is no number to go past, and it can never equal a code the library gives. 1C:Enterprise increases the right numeric part of any greatest code, which is a difference.
- In a set, every element written without a code is numbered after the codes the set holds in its series that are of the form under its prefix: given by hand, wherever they stand in the set, or given by the library to an element before it. A prefix that is another followed by digits alone, no prefix and `2`, has its room inside the room of that other one, and the two are numbered past one another. Two codes the library gives in one set never meet, and the statement of the set raises no error for it.
- The number of a deleted element that was the greatest is taken again, as in 1C:Enterprise.
- A code given to an element stays on the object when the write is refused, as its id does.
- The greatest code is read backwards from the room the prefix leaves, by the index of the code series, without a check of the form: the planner expects few rows of the form and would read the whole series for it. When the greatest code of the room is of another form, the series is read once more for the form alone.
- No table, no sequence and no column stands for the numbers: the script is what it was.

## Sources

- 1C:ИТС, «Автонумерация», <https://its.1c.ru/db/content/metod8dev/src/developers/platform/metod/applied/i8102745.htm>: a new code has leading zeros, always, so that the index orders the codes; with a prefix it is the next after the greatest code having the prefix, and without one it is the greatest code with its right numeric part increased, the rest unchanged.
- 1C:ИТС, «Особенности работы механизма автонумерации», <https://its.1c.ru/db/metod8dev/content/1550/hdoc>: numbers are issued per number space and per prefix, after the greatest issued, which the database is read for once; a number set by hand raises the greatest when it is greater; a greatest number of another form stops the numbering until it is corrected or deleted; and the greatest number is taken again after the greatest one is changed or deleted.
- 1C:Enterprise Platform FAQ, "Applied objects", <https://kb.1ci.com/1C_Enterprise_Platform/FAQ/Development/Standards/Applied_objects>: the code of a deleted greatest object is given again, and a code is locked from the moment it is issued until the object is written.
