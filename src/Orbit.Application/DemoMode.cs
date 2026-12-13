namespace Orbit.Application.Common;

/// <summary>
/// The read-only switch a demonstration deployment runs behind.
/// <para>
/// It is deliberately a single flag rather than a per-page rule: turning it on must not have to know
/// which screens exist. Everything that could change a record is refused at the two places a change
/// can physically happen — an HTTP request that writes, and <c>SaveChanges</c> — while reads, forms,
/// dialogs and exports stay exactly as they are in production. A visitor can open every form and
/// press every button; nothing lands in the database, and the answer they get is
/// <see cref="Notice"/>.
/// </para>
/// <para>
/// Login is the one write that has to survive, because a demo nobody can enter is not a demo:
/// session rows are exempt inside the guard, and any other system write (the seeder on first boot)
/// announces itself through <see cref="AllowSystemWrites"/>.
/// </para>
/// </summary>
public interface IDemoMode
{
    /// <summary>True when <c>IS_DEMO</c> says the process is showing the product, not running it.</summary>
    bool Enabled { get; }

    /// <summary>The Persian sentence every refused change reports, and the text of the shell banner.</summary>
    string Notice { get; }

    /// <summary>
    /// False only while <see cref="Enabled"/> and outside an <see cref="AllowSystemWrites"/> scope, i.e.
    /// the state in which a write has to be refused.
    /// </summary>
    bool AllowsWrites { get; }

    /// <summary>
    /// Opens a nested scope in which the guards stand aside. For the handful of writes the deployment
    /// itself has to perform — seeding an empty demo database, and nothing a request can trigger.
    /// </summary>
    IDisposable AllowSystemWrites();
}
