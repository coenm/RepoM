# Testing

Prefer AwesomeAssertions for unit test assertions over xUnit.Assert or TUnit.Assert.

# Synchronization

Use `System.Threading.Lock` for dedicated synchronization locks and lock the typed instance directly. Retain object-based locking when interoperability with an external monitor or `Monitor.Wait`/`Pulse` is required.
