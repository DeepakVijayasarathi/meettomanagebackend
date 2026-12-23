namespace iucs.meettomanage.application.Common
{
    /// <summary>
    /// Every money column is numeric(12,2) (MeetToManageDbContext.ConfigureConventions), so
    /// PostgreSQL silently rounds any extra decimals on write. Comparisons made in memory before
    /// that write (AmountPaid >= Amount, "exceeds the outstanding balance") must use the same
    /// 2-decimal value the database will store, or an invoice can be saved as PartiallyPaid with
    /// a zero balance (e.g. 100.005 paid against 100.01 — in memory 100.005 &lt; 100.01, in the DB
    /// both read 100.01) and then age into Overdue and suspend the family over nothing owed.
    /// </summary>
    public static class Money
    {
        /// <summary>Rounds to the 2 decimals the database stores, half away from zero (PostgreSQL's numeric rounding).</summary>
        public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
    }
}
