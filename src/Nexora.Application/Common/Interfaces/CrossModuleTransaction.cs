namespace Nexora.Application.Common.Interfaces;

/// <summary>
/// 🟧 Design 7.3 and 27.1: "Goods Receipt: one transaction", and design 22.1: Purchasing calls Inventory IN-PROCESS inside it.
/// Purchasing and Inventory each have their own DbContext (design 5.3: no shared tables, no cross-schema joins), so "one
/// SaveChanges" is not possible: this port is the one place where several module contexts share ONE database transaction.
///
/// <c>work</c> loads and changes tracked state in any module (it never saves). When it returns, every participating module saves,
/// in a fixed order, and the transaction commits: everything or nothing, outbox rows and audit rows included. If <c>work</c> or any
/// save throws, the transaction rolls back and the exception reaches the caller unchanged (so a 409 or a 422 stays a 409 or a 422).
///
/// <c>work</c> may run more than once: EF's retry strategy re-runs it from a clean slate after a transient SQL error (a dropped
/// connection, a deadlock victim). So it must LOAD what it needs inside the delegate and keep nothing from a previous run.
/// </summary>
public interface ICrossModuleTransaction
{
    Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
