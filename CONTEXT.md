# Infobase

The kernel of a business application on .NET and PostgreSQL with the semantics of 1C:Enterprise. It holds the registers and the catalogs of an application: the description of their objects and their data.

## Language

**Requisite**:
Additional data of an element of a catalog or of a record of a register, beyond its standard attributes; it takes no part in calculations. A requisite belongs to the catalog as a whole, never to a part of its elements alone: an element that has no use for one leaves it empty.
_Avoid_: Attribute, extension, additional attribute

**Tenant**:
A part of a store that holds the rows of one customer of the application. On behalf of one tenant the rows of another are neither seen nor changed.
_Avoid_: Organization, company, account
