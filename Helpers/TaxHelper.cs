using System.Globalization;
using VetCare.Models.Entities;

namespace VetCare.Helpers;

/// <summary>The three tax modes (Tax feature, section 2), stored in Bill.TaxMode and the Tax.Mode setting.</summary>
public static class TaxModes
{
    public const string None = "None";
    public const string Added = "Added";
    public const string Included = "Included";

    public static readonly IReadOnlyList<string> All = new[] { None, Added, Included };

    public static string Label(string mode) => mode switch
    {
        Added => "Tax added on top",
        Included => "Tax included in prices",
        _ => "No tax"
    };

    public static string Hint(string mode) => mode switch
    {
        Added => "Tax is added to the item prices.",
        Included => "Prices already include the tax.",
        _ => "Bills have no tax."
    };
}

/// <summary>A bill's amounts: what the receipt, the Billing pages and the report all show.</summary>
public readonly record struct TaxBreakdown(decimal Subtotal, decimal Tax, decimal Total, decimal TaxableSales, decimal NonTaxableSales);

/// <summary>
/// All tax math in one place (Tax feature, section 2), so the Create bill page, the receipt and the report agree.
/// The database applies the same formula when it saves a bill (VisitCharges.RecomputeAsync).
/// <list type="bullet">
/// <item>Taxable amount = the items marked taxable.</item>
/// <item>Added on top: tax = taxable × rate; total = items + tax.</item>
/// <item>Included in prices: tax = taxable − taxable ÷ (1 + rate); the total stays the sum of the items.</item>
/// <item>Tax is rounded to 2 decimals once per bill (half away from zero, like SQL Server's ROUND).</item>
/// </list>
/// </summary>
public static class TaxHelper
{
    /// <summary>The tax on <paramref name="taxable"/> for the mode and rate (%), rounded once.</summary>
    public static decimal TaxOn(decimal taxable, string mode, decimal rate)
    {
        if (taxable <= 0 || rate <= 0) return 0m;
        decimal tax = mode switch
        {
            TaxModes.Added => taxable * rate / 100m,
            TaxModes.Included => taxable - taxable / (1m + rate / 100m),
            _ => 0m
        };
        return Math.Round(tax, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Subtotal, tax and total for lines of (amount, taxable).</summary>
    public static TaxBreakdown Calculate(IEnumerable<(decimal Amount, bool Taxable)> lines, string mode, decimal rate)
    {
        decimal sum = 0, taxable = 0;
        foreach (var (amount, isTaxable) in lines)
        {
            sum += amount;
            if (isTaxable) taxable += amount;
        }
        return FromTotals(sum, taxable, TaxOn(taxable, mode, rate), mode);
    }

    public static TaxBreakdown Calculate(IEnumerable<BillItem> items, string mode, decimal rate) =>
        Calculate(items.Select(i => (i.Subtotal, i.IsTaxable)), mode, rate);

    /// <summary>A saved bill's breakdown, using its own stored tax (receipt: taxable / non-taxable sales).</summary>
    public static TaxBreakdown ForBill(Bill bill)
    {
        decimal sum = bill.Items.Sum(i => i.Subtotal);
        decimal taxable = bill.Items.Where(i => i.IsTaxable).Sum(i => i.Subtotal);
        return FromTotals(sum, taxable, bill.HasTax ? bill.TaxAmount : 0m, bill.TaxMode);
    }

    /// <summary>The breakdown from a bill's item total, taxable items and saved tax (Sales & tax summary).</summary>
    public static TaxBreakdown FromTotals(decimal sum, decimal taxable, decimal tax, string mode) => mode switch
    {
        TaxModes.Added => new TaxBreakdown(sum, tax, sum + tax, taxable, sum - taxable),
        TaxModes.Included => new TaxBreakdown(sum - tax, tax, sum, taxable - tax, sum - taxable),
        _ => new TaxBreakdown(sum, 0m, sum, 0m, sum)
    };

    // The clinic's current settings (copied onto each new bill) ---------------------------------------------------

    public static string CurrentMode
    {
        get
        {
            string mode = SettingsCache.GetText(SettingKeys.TaxMode);
            return TaxModes.All.Contains(mode) ? mode : TaxModes.None;
        }
    }

    public static decimal CurrentRate => Math.Clamp(Math.Round(SettingsCache.GetMoney(SettingKeys.TaxRate), 2), 0m, 30m);

    public static string CurrentLabel
    {
        get
        {
            string label = SettingsCache.GetText(SettingKeys.TaxLabel).Trim();
            return label.Length == 0 ? "Tax" : label;
        }
    }

    public static bool ConsultationTaxable => SettingsCache.GetBool(SettingKeys.TaxConsultationTaxable);

    /// <summary>"12%" or "12.5%".</summary>
    public static string RateText(decimal rate) => rate.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    /// <summary>"VAT (12%)".</summary>
    public static string LineLabel(string label, decimal rate) => label + " (" + RateText(rate) + ")";

    /// <summary>The live preview in Settings → Tax: "Subtotal ₱1,000.00 + VAT ₱120.00 = Total ₱1,120.00".</summary>
    public static string Preview(string mode, decimal rate, string label)
    {
        var b = Calculate(new[] { (1000m, true) }, mode, rate);
        return mode == TaxModes.None
            ? "Total " + CurrencyHelper.Peso(b.Total)
            : "Subtotal " + CurrencyHelper.Peso(b.Subtotal) + " + " + label + " " + CurrencyHelper.Peso(b.Tax) + " = Total " + CurrencyHelper.Peso(b.Total);
    }
}
