# Tenant as a standard column filled by PostgreSQL

A store can keep tenants: the rows of one customer of the application are never seen or changed on behalf of another, and the database itself enforces it. The tenant is a standard column of every table, which PostgreSQL fills from a setting of the transaction and which every key and index starts with. It is neither a field of the record and element classes nor a column added outside the library.

## Considered Options

- A standard column, filled from the setting of the transaction (chosen): the value and the policy have one source, so a session carries no tenant of its own, and a missing setting fails closed, as nothing is read and nothing is written.
- A dimension of every register and a requisite of every element, as the README advised until now: the library would not change and the keys would be right; but the tenant would be a part of every record, of every slice and of every row of a virtual table, and one condition without it would read, sum or delete across tenants.
- A column that the application adds after the script of the library: the library would stay simple, but its keys and its `ON CONFLICT` would know nothing of the tenant, and two tenants with the same dimensions would meet on rows invisible to each other.
- A tenant carried by the session and passed as a parameter: convenient for a simple application, but the session and the setting of the transaction would be two sources of one truth.

## Consequences

- A store that keeps no tenant is what it was; tenancy is a setting of the store.
- A session of such a store works in a transaction of the caller alone, where the setting is already set. It opens over the connection and the transaction of the caller, opens, commits and closes nothing of its own, and refuses to read or write without a transaction.
- The creation script enables and forces row-level security and creates the policy of every table. Only a superuser or a role with `BYPASSRLS` sees every tenant, so the application runs under neither.
- No primary key guards a global uniqueness any more: an id, a code or a recorder is unique within a tenant.
- The totals table is locked as a whole. A recalculation, or the first write of a tenant that has no totals yet, pauses the writes of its register in every tenant while it runs.
- `EnsureCreated` adds nothing to a table that exists: tenancy is for a new store, and the application migrates an old one itself.
