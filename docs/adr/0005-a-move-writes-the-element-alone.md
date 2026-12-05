# A move writes the element alone

An element of a hierarchical catalog is moved under another parent, or to the root, in one call: `MoveAsync`. As in 1C:Enterprise a move of a group is a write of the group alone: every element points to its parent, so what is under the moved element goes with it without a write of its own. The call takes the id of the element, its new parent and, when the application gives it, the version of the element as it was read.

## Considered Options

- The element alone, by its id (chosen): one statement, and what is under the element is neither read nor written. It keeps its parent and the version of its row, so an object read before the move under the moved element is still written by an update. The move checks what an update checks of the element and of its parent: the element is stored and of the version given, the parent is stored, is a group where only a group can stand above, has the owner of the element in an owned catalog, and is neither the element itself nor below it.
- An update with the parent changed on the object: what there was. The element is read first and written whole, so a move is two calls and writes every requisite of the element, which a move never looked at. `UpdateAsync` stays as it is for an element changed in more than its parent.
- The element and everything under it, all under the new parent: a branch brought to one level in one call. It is no move: what was under the element would stand beside it, and every row of the branch would be written.
- What is under the element moved out of it, the element staying where it is: a move of one parent's children, where a cycle is to be told apart for each child among its siblings and what is below them.
- A set of elements to one parent, as a selection is moved into a group in 1C:Enterprise: one statement for many elements, checked as a set is. `UpdateManyAsync` moves a set whose elements were read; a call that takes ids alone is left for a change of its own.
- The version required, as an update requires it: a move writes the parent alone and changes nothing else, as a delete and a mark overwrite nothing, and it takes the version as they do. Zero does not check it.
- The version of the written row answered: nothing is answered, as a delete and a mark answer nothing. An element the application holds is read again before it is updated, as after a mark.

## Consequences

- The moved element changes version, and nothing else does: an object read before the move is refused by an update until the element is read again, and an object read before the move under the moved element is written as it was.
- The owner of the element does not change. A parent of another owner refuses the move as it refuses an update, and the owner of a parent is not carried down to what is under it.
- The code of the element stays as it is. In a catalog whose codes are unique within the parent the code can be taken under the new parent, the root included: the index of the code series refuses the move, and the sentence says so without the code, which the move does not read. Inside a transaction the violation aborts it, as it does for one element written alone.
- A flat catalog is refused before a transaction opens: its elements have no parent to change.
- No lock is taken. Two transactions that move two elements under each other each see the tree as it stands and both pass, and what they leave is a cycle, as two updates that change a parent do. The recursive queries stop at a cycle, so nothing hangs.
- `CreateScript` is what it was: no table, no column and no index stands for a move.
