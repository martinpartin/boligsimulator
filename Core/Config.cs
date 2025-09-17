using System.Text.Json;
using System.Text.Json.Serialization;
namespace boligsimulator.Core;

public record HistoricalYearEntry(
    int Year,
    decimal AnnualInterest,
    decimal AnnualInflation,
    decimal? AnnualUnemployment // valgfri
);

public class HistoricalConfig
{
    [JsonPropertyName("startYear")] public int StartYear { get; set; }
    [JsonPropertyName("years")] public List<HistoricalYearEntry> Years { get; set; } = new();
    [JsonPropertyName("notes")] public string? Notes { get; set; }

    public static HistoricalConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        var cfg = JsonSerializer.Deserialize<HistoricalConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        if (cfg == null) throw new InvalidOperationException("Kunne ikke parse historisk config.");
        return cfg;
    }

    public (List<decimal> interestMonthly, List<decimal> inflationMonthly, List<decimal>? unemploymentMonthly) ExpandToMonthly()
    {
        var interest = new List<decimal>();
        var infl = new List<decimal>();
        List<decimal>? unemp = null;
        if (Years.Any(y => y.AnnualUnemployment.HasValue)) unemp = new List<decimal>();
        foreach (var y in Years.OrderBy(y=>y.Year))
        {
            // Enkel fordeling: konstant månedlig rente = annualInterest; inflasjon konverteres til ekv. månedlig rate slik at (1+m)^12 ≈ 1+annual
            var monthlyInfl = (decimal)(Math.Pow((double)(1 + y.AnnualInflation), 1.0 / 12.0) - 1.0);
            for (int m=0;m<12;m++)
            {
                interest.Add(y.AnnualInterest);
                infl.Add(monthlyInfl);
                if (unemp != null)
                {
                    unemp.Add(y.AnnualUnemployment ?? 0m);
                }
            }
        }
        return (interest, infl, unemp);
    }
}