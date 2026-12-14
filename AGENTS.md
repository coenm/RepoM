# Testing

Prefer AwesomeAssertions for unit test assertions over xUnit.Assert or TUnit.Assert.
Every test must include at least one explicit assertion, including asynchronous tests, to satisfy Sonar rule csharpsquid:S2699.

# Synchronization

Use `System.Threading.Lock` for dedicated synchronization locks and lock the typed instance directly. Retain object-based locking when interoperability with an external monitor or `Monitor.Wait`/`Pulse` is required.
