using boligsimulator.Core;
using System.Linq;
using System.IO;
using System.Globalization;

// Enkel oppstart av simulering av boligmarked i Oslo.
// Vi kjører et definert antall måneder og skriver ut årlige nøkkeltall.

List<decimal>? interestPath = null;
List<decimal>? inflationPath = null;
List<decimal>? unemploymentPath = null;
int startYear = 2000;
var cfgPath = Path.Combine(AppContext.BaseDirectory, "historical_config.json");
if (File.Exists(cfgPath))
{
	try
	{
		var cfg = HistoricalConfig.Load(cfgPath);
		startYear = cfg.StartYear;
	(interestPath, inflationPath, unemploymentPath) = cfg.ExpandToMonthly();
	Console.WriteLine($"Lastet historisk konfig: {cfg.Years.Count} år (start {startYear}) - {(unemploymentPath!=null?"med":"uten")} arbeidsledighetsbane");
	}
	catch (Exception ex)
	{
		Console.WriteLine($"Kunne ikke laste historical_config.json: {ex.Message}. Fortsetter uten faste baner.");
	}
}

var simulation = new Simulation(
	seed: 42,
	initialPersons: 500,
	initialUnits: 400,
	startYear: startYear,
	interestPath: interestPath,
	inflationPath: inflationPath,
	unemploymentPath: unemploymentPath);

int months = 480; // 40 år
simulation.Run(months, (month, market) =>
{
	if (month % 12 == 0)
	{
		var stats = market.GetStats();
		var allPersons = market.Persons;
		var adults = allPersons.Where(p => p.AgeMonths / 12 >= 18).ToList();
		var adultAvgMonthly = adults.Any() ? adults.Average(p => p.MonthlyGrossIncome) : 0m;
		decimal adultMedianMonthly = 0m;
		if (adults.Count > 0)
		{
			var ordered = adults.Select(a => a.MonthlyGrossIncome).OrderBy(x => x).ToList();
			adultMedianMonthly = ordered[ordered.Count / 2];
		}
		var adultAvgAnnual = adultAvgMonthly * 12m;
		var adultMedianAnnual = adultMedianMonthly * 12m;
		int yearIndex = month / 12; // 1-basert indeks
		int calendarYear = startYear + yearIndex - 1;
		var culture = CultureInfo.GetCultureInfo("nb-NO");
		string F0(decimal v) => v.ToString("N0", culture); // tusenskille, ingen desimaler
		string F2(decimal v) => v.ToString("N2", culture);
		Console.WriteLine(
			$"År {calendarYear}: Pris snitt {F0(stats.AveragePrice)}, median {F0(stats.MedianPrice)}, CPI {stats.CpiIndex:F3}, inflasjon {F2(stats.InflationRate*100)}%, rente {F2(stats.InterestRate*100)}%, arbled {F2(stats.UnemploymentRate*100)}%, enheter {stats.TotalUnits}, ledige {stats.VacantUnits}, personer {allPersons.Count}, snitt voksen år {F0(adultAvgAnnual)}, median voksen år {F0(adultMedianAnnual)}");
	}
});

Console.WriteLine("Simulering ferdig.");
