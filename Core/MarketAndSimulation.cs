namespace boligsimulator.Core;

public record MarketStats(
    decimal AveragePrice,
    decimal MedianPrice,
    decimal RealAveragePrice,
    decimal RealMedianPrice,
    decimal CpiIndex,
    decimal InflationRate,
    int TotalUnits,
    int VacantUnits,
    int Persons,
    decimal InterestRate,
    decimal UnemploymentRate
);

public class HousingMarket
{
    private readonly Random _rng;
    public List<Person> Persons { get; } = new();
    public List<HousingUnit> Units { get; } = new();
    public int StartYear { get; }

    private readonly int _baselinePopulation;

    // Produktivitetsvekst (nominell reallønnsvekst per år) – kan justeres
    public decimal ProductivityAnnual { get; } = 0.015m; // 1.5% p.a.
    private readonly decimal _monthlyProdGrowth; // (1+annual)^(1/12)-1
    // Akkumulert produktivitetsindeks (real) – starter på 1 og vokser med produktivitetsvekst
    public decimal ProductivityIndex { get; private set; } = 1.0m;

    public decimal CurrentInterestRate { get; private set; } = 0.035m; // 3.5% (moderne default)
    public decimal ConstructionCostIndex { get; private set; } = 1.0m; // starter på 1
    // Inflasjon
    public decimal CurrentInflationRate { get; private set; } = 0.02m / 12m; // ca 2% årlig mål
    public decimal CpiIndex { get; private set; } = 1.0m;
    // Arbeidsmarked
    public decimal CurrentUnemploymentRate { get; private set; } = 0.03m; // 3%

    private int _nextUnitId = 1;
    private int _nextPersonId = 1;

    // Override serier (historiske): hvis satt brukes verdien for hver måned i stedet for stochastisk generering
    private readonly List<decimal>? _interestPath;
    private readonly List<decimal>? _inflationPath;
    private readonly List<decimal>? _unemploymentPath;
    private int _monthIndex = 0;

    public HousingMarket(int initialPersons, int initialUnits, int seed, int startYear = 2025,
        IEnumerable<decimal>? interestPath = null,
        IEnumerable<decimal>? inflationPath = null,
        IEnumerable<decimal>? unemploymentPath = null)
    {
        _rng = new Random(seed);
        StartYear = startYear;
        _monthlyProdGrowth = (decimal)Math.Pow((double)(1 + ProductivityAnnual), 1.0 / 12.0) - 1m;
        if (interestPath != null) _interestPath = interestPath.ToList();
        if (inflationPath != null) _inflationPath = inflationPath.ToList();
        if (unemploymentPath != null) _unemploymentPath = unemploymentPath.ToList();
        if (startYear == 2000)
        {
            CurrentInterestRate = 0.065m; // høyere nominell rente rundt 2000
            ConstructionCostIndex = 0.75m; // lavere reale kostnivå vs "2025 baseline"
            HistoricalSeedYear2000(initialPersons, initialUnits);
        }
        else
        {
            StandardSeed(initialPersons, initialUnits);
        }
        _baselinePopulation = Persons.Count; // referanse for immigrasjon
    }

    private void StandardSeed(int initialPersons, int initialUnits)
    {
        for (int i = 0; i < initialPersons; i++)
        {
            var age = _rng.Next(20 * 12, 80 * 12);
            Persons.Add(new Person(_nextPersonId++, age, _rng));
        }
        for (int i = 0; i < initialUnits; i++)
        {
            Units.Add(RandomUnit());
        }
        foreach (var unit in Units.Where(u => u.ForSale).OrderBy(_ => _rng.Next()).Take(Persons.Count / 2))
        {
            var p = Persons[_rng.Next(Persons.Count)];
            unit.ForSale = false;
            unit.Owner = p;
            p.OwnedUnits.Add(unit);
        }
    }

    private void HistoricalSeedYear2000(int initialPersons, int initialUnits)
    {
        // 1) Generer personer, men med litt lavere start-sparing (år 2000 reelt nivå)
        for (int i = 0; i < initialPersons; i++)
        {
            var age = _rng.Next(22 * 12, 78 * 12); // litt smalere
            var p = new Person(_nextPersonId++, age, _rng);
            // Skaler ned inntekt litt (reelt lønnsnivå lavere) ved å trekke 15%
            p.AdjustSavings(-(p.Savings - _rng.Next(30_000, 180_000))); // juster ned sparing
            p.ScaleMonthlyIncome(0.85m);
            Persons.Add(p);
        }

        // 2) Generer boliger med lavere prisnivå (byggkostindex allerede lavere)
        for (int i = 0; i < initialUnits; i++)
        {
            Units.Add(RandomUnit());
        }

        // 3) Par-dannelse: ca 45% av voksne 25-55 i par
        var candidates = Persons.Where(p => !p.IsDead && p.AgeMonths/12 >=25 && p.AgeMonths/12 <=55).OrderBy(_ => _rng.Next()).ToList();
        int pairsTarget = (int)(candidates.Count * 0.45 / 2);
        int formed = 0;
        for (int i = 0; i + 1 < candidates.Count && formed < pairsTarget; i+=2)
        {
            var a = candidates[i];
            var b = candidates[i+1];
            if (a.Partner == null && b.Partner == null)
            {
                a.ForcePartner(b); formed++;
            }
        }

        // 4) Barn: for par der alder 30-50: sannsyn for 1-3 barn
        foreach (var p in Persons.Where(p => p.Partner != null))
        {
            var ageYears = p.AgeMonths/12;
            if (ageYears >= 30 && ageYears <= 50 && _rng.NextDouble() < 0.55)
            {
                int num = 1 + _rng.Next(3); // 1-3
                for (int k=0;k<num;k++)
                {
                    var child = CreateChildPerson(_rng);
                    p.Children.Add(child);
                    p.Partner!.Children.Add(child);
                }
            }
        }

        // 5) Eierandel: sikte på ~65% av husholdningsrelevante voksne (25+) eier minst én enhet
        var adults = Persons.Where(p => p.AgeMonths/12 >= 25).OrderBy(_ => _rng.Next()).ToList();
        int targetOwners = (int)(adults.Count * 0.65);
        // Sorter boliger etter pris (billige først) for initial allokering
        var unsoldUnits = Units.Where(u => u.ForSale).OrderBy(u => u.Price).ToList();
        int ownerIndex = 0;
        foreach (var adult in adults)
        {
            if (ownerIndex >= targetOwners) break;
            var unit = unsoldUnits.FirstOrDefault();
            if (unit == null) break;
            unsoldUnits.RemoveAt(0);
            // Sett som eid
            unit.ForSale = false;
            unit.Owner = adult;
            adult.OwnedUnits.Add(unit);
            // Opprett historisk boliglån med delvis nedbetaling
            var loanAgeYears = _rng.Next(0, 16); // 0-15 år gammelt lån
            var loanAgeMonths = loanAgeYears * 12 + _rng.Next(12);
            decimal appreciation = 1m + 0.03m * loanAgeYears; // antatt enkel 3%/år prisvekst
            var originalPrice = unit.Price / appreciation;
            var originalPrincipal = originalPrice * 0.85m; // 85% LTV historisk
            var remaining = originalPrincipal * (1 - (decimal)loanAgeMonths / 300m); // lineær nedbetaling antatt
            if (remaining < 0) remaining = 0;
            var mortgage = new Mortgage(remaining, originalPrice, CurrentInterestRate);
            unit.Mortgage = mortgage;
            ownerIndex++;
        }

        // 6) Leiemarked: tildel leietakere til halvparten av gjenværende leie-enheter
        var rentalUnits = Units.Where(u => u.ForRent && u.Tenant == null && u.ForSale).OrderBy(_ => _rng.Next()).ToList();
        int allocate = rentalUnits.Count / 2;
        var renterPool = Persons.Where(p => p.OwnedUnits.Count==0).OrderBy(p => p.Savings).ThenBy(_ => _rng.Next()).ToList();
        for (int i=0; i<allocate && i<rentalUnits.Count && i<renterPool.Count; i++)
        {
            var ru = rentalUnits[i];
            var renter = renterPool[i];
            ru.Tenant = renter;
            // Merk enheten ikke til salgs siden den er utleid (eier i denne setup: uspesifisert investor)
            ru.ForSale = false;
        }
    }

    private HousingUnit RandomUnit()
    {
        var bedrooms = _rng.Next(1, 6);
        var basePrice = 2_500_000m + bedrooms * 750_000m + (decimal)_rng.Next(-200_000, 300_000);
        var adjusted = basePrice * ConstructionCostIndex;
        bool hasGarden = bedrooms >= 3 && _rng.NextDouble() < 0.6;
        bool hasParking = _rng.NextDouble() < 0.55;
        double distJob = Math.Round(_rng.NextDouble() * 20, 2); // 0-20 km
        double distKinder = Math.Round(0.1 + _rng.NextDouble() * 5, 2); // 0.1-5.1 km
        var featureMultiplier = 1m;
        if (hasGarden) featureMultiplier += 0.07m;
        if (hasParking) featureMultiplier += 0.04m;
        featureMultiplier += (decimal)Math.Max(0, (5 - distJob) * 0.01); // opptil +5%
        featureMultiplier += (decimal)Math.Max(0, (3 - distKinder) * 0.01); // opptil +3%
        adjusted *= featureMultiplier;
        // Andel av enheter tilbys som utleie (f.eks 20%)
        bool forRent = _rng.NextDouble() < 0.2;
        decimal? monthlyRent = null;
        if (forRent)
        {
            // Enkel leiepris: (pris * 0.03 årlig) / 12 + feature justering
            var annualYield = adjusted * 0.03m;
            monthlyRent = Math.Round(annualYield / 12m * (hasGarden ? 1.05m : 1m) * (hasParking ? 1.02m : 1m), 0);
        }
        return new HousingUnit(_nextUnitId++, $"Adresse {_nextUnitId}", bedrooms, adjusted, this, hasGarden, hasParking, distJob, distKinder, forRent, monthlyRent);
    }

    public void MonthTick()
    {
        // Rente: bruk historisk path hvis satt
        if (_interestPath != null && _monthIndex < _interestPath.Count)
        {
            CurrentInterestRate = _interestPath[_monthIndex];
        }
        else
        {
            var drift = (0.03m - CurrentInterestRate) * 0.05m; // mot 3%
            var shock = (decimal)(_rng.NextDouble() - 0.5) * 0.002m;
            CurrentInterestRate = Math.Clamp(CurrentInterestRate + drift + shock, 0.01m, 0.08m);
        }

        // Inflasjon: historisk path eller mean reversion mot 2% årlig
        if (_inflationPath != null && _monthIndex < _inflationPath.Count)
        {
            CurrentInflationRate = _inflationPath[_monthIndex];
        }
        else
        {
            var targetMonthly = 0.02m / 12m;
            var idrift = (targetMonthly - CurrentInflationRate) * 0.25m; // raskere mean reversion
            var ishock = (decimal)(_rng.NextDouble() - 0.5) * 0.0004m; // ±0.04pp
            CurrentInflationRate = Math.Clamp(CurrentInflationRate + idrift + ishock, -0.005m, 0.01m); // -0.5% til +1% pr mnd bounds
        }
        CpiIndex *= (1 + CurrentInflationRate);
    // Oppdater produktivitetsindeks (real vekst)
    ProductivityIndex *= (1 + _monthlyProdGrowth);

        // Arbeidsledighet: bruk path hvis tilgjengelig
        if (_unemploymentPath != null && _monthIndex < _unemploymentPath.Count)
        {
            CurrentUnemploymentRate = _unemploymentPath[_monthIndex];
        }
        else
        {
            var targetU = 0.04m;
            var uDrift = (targetU - CurrentUnemploymentRate) * 0.05m;
            var uShock = (decimal)(_rng.NextDouble() - 0.5) * 0.002m; // +/-0.2pp
            CurrentUnemploymentRate = Math.Clamp(CurrentUnemploymentRate + uDrift + uShock, 0.01m, 0.12m);
        }

        // Bestem hvem som er arbeidsledig / får jobb denne måneden (kun personer < pensjonsalder og ikke pensjonister)
        var eligible = Persons.Where(p => !p.IsDead && p.EmploymentStatus != EmploymentStatus.Retired).ToList();
        if (eligible.Count > 0)
        {
            int desiredUnemployed = (int)Math.Round(eligible.Count * (double)CurrentUnemploymentRate);
            var currentlyUnemployed = eligible.Where(p => p.EmploymentStatus == EmploymentStatus.Unemployed).ToList();
            int delta = desiredUnemployed - currentlyUnemployed.Count;
            if (delta > 0)
            {
                // Legg til flere arbeidsledige: tilfeldig fra ansatte
                var toLayoff = eligible.Where(p => p.EmploymentStatus == EmploymentStatus.Employed)
                    .OrderBy(_ => _rng.Next())
                    .Take(delta)
                    .ToList();
                foreach (var p in toLayoff) p.GetType().GetProperty("EmploymentStatus")!.SetValue(p, EmploymentStatus.Unemployed);
            }
            else if (delta < 0)
            {
                // Re-ansett noen arbeidsledige
                var toHire = currentlyUnemployed.OrderBy(_ => _rng.Next()).Take(-delta).ToList();
                foreach (var p in toHire) p.GetType().GetProperty("EmploymentStatus")!.SetValue(p, EmploymentStatus.Employed);
            }
        }

        // Byggekostindeks endres
        var cShock = (decimal)(_rng.NextDouble() - 0.5) * 0.01m;
        ConstructionCostIndex = Math.Clamp(ConstructionCostIndex * (1 + cShock), 0.7m, 2.0m);

        // Nybygg sannsynlighet avhengig av prisnivå og kost
        if (_rng.NextDouble() < 0.02)
        {
            var count = 1 + _rng.Next(3);
            for (int i = 0; i < count; i++) Units.Add(RandomUnit());
        }

    // Prisjustering basert på tilbud/etterspørsel (+ inflasjon innbakt)
        AdjustPrices();

        // Person ticks
        foreach (var p in Persons)
        {
            p.MonthTick(this);
        }

        // Håndter dødsfall og arv etter at alle har oppdatert seg denne måneden
        HandleDeathsAndInheritance();

        // Oppdater boliglån og trekk betaling fra eier
        foreach (var u in Units)
        {
            if (u.Mortgage != null && u.Owner != null)
            {
                var payment = u.Mortgage.MonthTick(CurrentInterestRate);
                // Hvis eier ikke har nok sparing: tillat negativ (gjeld) midlertidig eller juster
                u.Owner.AdjustSavings(-payment);
            }
            // Leieinntektsstrøm: hvis enhet har leietaker og eier finnes (for nå: anta investor hvis Owner==null -> ingen strøm)
            if (u.ForRent && u.Tenant != null && u.Owner != null && u.MonthlyRent.HasValue)
            {
                var grossRent = u.MonthlyRent.Value;
                // Vedlikeholdskost (enkelt): 8% av brutto husleie
                var maintenance = Math.Round(grossRent * 0.08m, 0);
                var net = grossRent - maintenance;
                // Leietaker betaler leie (trekkes fra sparing, kan gå negativt)
                u.Tenant.AdjustSavings(-grossRent);
                // Eier mottar netto etter kostnad
                u.Owner.AdjustSavings(net);
            }
        }

        // Tvangssalgparametre
        const int negativeMonthsThreshold = 6; // må ha vært negativ minst 6 måneder på rad
        const decimal severeNegativeLevel = -150_000m; // og under denne grensen

        // Marker kandidater for tvangssalg
        foreach (var p in Persons)
        {
            if (!p.IsDead && p.OwnedUnits.Count > 0 && !p.FlaggedForForcedSale)
            {
                if (p.ConsecutiveNegativeSavingsMonths >= negativeMonthsThreshold && p.Savings <= severeNegativeLevel)
                {
                    p.FlaggedForForcedSale = true;
                }
            }
        }
        // Utfør tvangssalg (enkelt: selg alle eide enheter — kunne vært primær først)
        foreach (var p in Persons.Where(p => p.FlaggedForForcedSale).ToList())
        {
            foreach (var unit in p.OwnedUnits.ToList())
            {
                // Realiser eventuelt overskudd (negativ sparing + salgsproveny gjør at tvangssalg kan nullstille situasjonen)
                var salePrice = unit.Price;
                var mortgage = unit.Mortgage?.PrincipalRemaining ?? 0m;
                var equity = salePrice - mortgage;
                p.AdjustSavings(equity);
                unit.Owner = null;
                unit.Mortgage = null;
                unit.ForSale = true;
                p.OwnedUnits.Remove(unit);
            }
            // Reset flagg og teller etter gjennomført salg
            p.FlaggedForForcedSale = false;
            p.ConsecutiveNegativeSavingsMonths = 0;
        }

        // Personen oppdaterer selv sin lønn basert på talent * aldersmultiplikator * produktivitet * prisnivå
        // (Ingen direkte skalering her lenger.)

        // Immigrasjon / emigrasjon etter at dødsfall er håndtert
        HandleMigration();
        _monthIndex++;
    }

    public Person CreateChildPerson(Random rng)
    {
        var child = new Person(_nextPersonId++, 0, rng);
        // Barn skal ha 0 inntekt (GenerateIncome håndterer <18) og lite sparing
        return child;
    }

    private void HandleDeathsAndInheritance()
    {
        var dead = Persons.Where(p => p.IsDead).ToList();
        if (dead.Count == 0) return;
        foreach (var d in dead)
        {
            // Arv: Partner først, ellers fordeles til barn likt, ellers ignoreres (går tapt)
            if (d.Partner != null && !d.Partner.IsDead)
            {
                // Overfør sparing
                d.Partner.AdjustSavings(d.Savings);
                // Overfør eiendom (inkl. lån)
                foreach (var u in d.OwnedUnits.ToList())
                {
                    u.Owner = d.Partner;
                    d.Partner.OwnedUnits.Add(u);
                }
                d.OwnedUnits.Clear();
            }
            else if (d.Children.Any())
            {
                var livingChildren = d.Children.Where(c => !c.IsDead).ToList();
                if (livingChildren.Count > 0)
                {
                    var share = d.Savings / livingChildren.Count;
                    foreach (var c in livingChildren)
                    {
                        c.AdjustSavings(share);
                    }
                    foreach (var u in d.OwnedUnits.ToList())
                    {
                        // Fordel eiendom tilfeldig blant levende barn
                        var heir = livingChildren[_rng.Next(livingChildren.Count)];
                        u.Owner = heir;
                        heir.OwnedUnits.Add(u);
                    }
                    d.OwnedUnits.Clear();
                }
            }
            else
            {
                // Ingen arvinger -> enheter legges ut for salg (frigjøres til markedet)
                foreach (var u in d.OwnedUnits)
                {
                    u.Owner = null;
                    u.Mortgage = null; // forenkling, lånet oppgjort av boet
                    u.ForSale = true;
                }
                d.OwnedUnits.Clear();
            }
        }
        // Fjern døde fra markedet
        Persons.RemoveAll(p => p.IsDead);
    }

    private void HandleMigration()
    {
        // Immigrasjon: hvis befolkning < baseline, fyll inn litt raskere
        if (Persons.Count < _baselinePopulation)
        {
            int deficit = _baselinePopulation - Persons.Count;
            int toAdd = Math.Min(10, Math.Max(1, deficit / 10)); // legg til noen få om gangen
            for (int i = 0; i < toAdd; i++) AddImmigrant();
        }
        else
        {
            // Litt sannsynlighet for vanlig immigrasjon (netto vekst) selv over baseline
            if (_rng.NextDouble() < 0.01)
            {
                AddImmigrant();
            }
        }

        // Emigrasjon: tilfeldig fjerne noen uten eiendom og uten partner/barn
        if (Persons.Count > _baselinePopulation * 1.25)
        {
            var candidates = Persons.Where(p => p.OwnedUnits.Count == 0 && p.Partner == null && p.Children.Count == 0).ToList();
            if (candidates.Count > 0)
            {
                int remove = Math.Min(5, candidates.Count / 20 + 1);
                for (int i = 0; i < remove; i++)
                {
                    var pick = candidates[_rng.Next(candidates.Count)];
                    candidates.Remove(pick);
                    Persons.Remove(pick);
                }
            }
        }
    }

    private void AddImmigrant()
    {
        int age = _rng.Next(22 * 12, 50 * 12);
        var p = new Person(_nextPersonId++, age, _rng);
        // Immigrant sparing: noe lavere median enn innfødte
        p.AdjustSavings(-(p.Savings - _rng.Next(40_000, 160_000)));
        Persons.Add(p);
        // Forsøk å leie raskt hvis prispress (ingen eide enheter ledige)
        var rental = Units.Where(u => u.ForRent && u.Tenant == null && !u.ForSale).OrderBy(_ => _rng.Next()).FirstOrDefault();
        if (rental != null)
        {
            rental.Tenant = p;
        }
        else
        {
            // Evt. forsøke å kjøpe rimelig enhet hvis nok sparing
            var affordable = Units.Where(u => u.ForSale && u.Price < p.Savings * 4m).OrderBy(u => u.Price).FirstOrDefault();
            if (affordable != null)
            {
                // Simuler kjøp (bruker Person.BuyUnit indirekte ved å kalle samme logikk?)
                // For å unngå duplisering kan vi etterlate til EvaluateHousingNeed senere.
            }
        }
    }

    private void AdjustPrices()
    {
        if (Units.Count == 0 || Persons.Count == 0) return;

        var demandProxy = Persons.Count;
        var supply = Units.Count;
        var ratio = demandProxy / (decimal)Math.Max(1, supply);

        // Beregn pris/inntekt forhold (median pris / median årlig bruttoinntekt)
        var orderedPrices = Units.Select(u => u.Price).OrderBy(p => p).ToList();
        var medianPrice = orderedPrices[orderedPrices.Count / 2];
        var orderedAnnualIncome = Persons
            .Select(p => p.MonthlyGrossIncome * 12m)
            .OrderBy(i => i)
            .ToList();
        var medianIncome = orderedAnnualIncome[Math.Max(0, orderedAnnualIncome.Count / 2)];
        if (medianIncome <= 0) medianIncome = 1; // guard
        var priceIncomeRatio = medianPrice / medianIncome;
        const decimal targetRatio = 8m; // ønsket langsiktig nivå
        // Hvis ratio > target => negativt trykk; hvis lav => positiv støtte
        var ratioGap = priceIncomeRatio - targetRatio;
        // Skalering: ±2% årlig (ca 0.0016 månedlig) per 10% avvik -> her enkel lineær ~0.02 * (gap/target)
        var priceIncomePressure = -(ratioGap / targetRatio) * 0.02m; // typisk mellom -2% og +2% før øvrige faktorer

        foreach (var unit in Units)
        {
            var baseMove = (decimal)(_rng.NextDouble() - 0.5) * 0.005m; // +/-0.5%
            var pressure = (ratio - 0.8m) * 0.01m; // hvis ratio > 0.8 -> opp
            var interestEffect = -(CurrentInterestRate - 0.03m) * 0.5m; // høyere rente -> press ned
            // Feature premium: attraktive attributter holder bedre pris og kan få litt ekstra oppside
            decimal featurePremium = 0;
            if (unit.HasGarden) featurePremium += 0.002m;
            if (unit.HasParking) featurePremium += 0.001m;
            // Nærhet (omregnes til premie)
            featurePremium += (decimal)Math.Max(0, (5 - unit.DistanceToJobCenterKm) * 0.0005);
            featurePremium += (decimal)Math.Max(0, (3 - unit.DistanceToKindergartenKm) * 0.0007);
            // Inflasjonsdrift – la nominelle priser følge inflasjon i tillegg
            var inflationDrift = CurrentInflationRate;
            var delta = baseMove + pressure + interestEffect + featurePremium + priceIncomePressure + inflationDrift;
            unit.Price = Math.Max(500_000m, unit.Price * (1 + delta));
            // Indekser leie hvis utleid
            if (unit.ForRent && unit.MonthlyRent.HasValue && unit.Tenant != null)
            {
                unit.MonthlyRent = Math.Max(1, Math.Round(unit.MonthlyRent.Value * (1 + CurrentInflationRate)));
            }
        }
    }

    public MarketStats GetStats()
    {
        var prices = Units.Select(u => u.Price).OrderBy(p => p).ToList();
        if (prices.Count == 0) return new MarketStats(0,0,0,0,CpiIndex,CurrentInflationRate,0,0,Persons.Count, CurrentInterestRate, CurrentUnemploymentRate);
        var avg = prices.Average();
        var median = prices[prices.Count / 2];
        var vacant = Units.Count(u => u.ForSale);
        var realAvg = (decimal)avg / (CpiIndex == 0 ? 1 : CpiIndex);
        var realMedian = median / (CpiIndex == 0 ? 1 : CpiIndex);
        return new MarketStats((decimal)avg, median, realAvg, realMedian, CpiIndex, CurrentInflationRate, Units.Count, vacant, Persons.Count, CurrentInterestRate, CurrentUnemploymentRate);
    }
}

public class Simulation
{
    public HousingMarket Market { get; }

    public Simulation(int seed, int initialPersons, int initialUnits, int startYear = 2025,
        IEnumerable<decimal>? interestPath = null,
        IEnumerable<decimal>? inflationPath = null,
        IEnumerable<decimal>? unemploymentPath = null)
    {
        Market = new HousingMarket(initialPersons, initialUnits, seed, startYear, interestPath, inflationPath, unemploymentPath);
    }

    public void Run(int months, Action<int, HousingMarket>? callback = null)
    {
        for (int m = 1; m <= months; m++)
        {
            Market.MonthTick();
            callback?.Invoke(m, Market);
        }
    }
}
