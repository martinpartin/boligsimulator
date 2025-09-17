namespace boligsimulator.Core;

public enum LifeStage
{
    YoungSingle,
    CoupleNoKids,
    FamilyWithKids,
    EmptyNest,
    Retired
}

public enum EmploymentStatus
{
    Employed,
    Unemployed,
    Retired
}

public class Person
{
    public int Id { get; }
    public int AgeMonths { get; private set; }
    public EmploymentStatus EmploymentStatus { get; private set; }
    public LifeStage LifeStage { get; private set; }
    public Person? Partner { get; private set; }
    public List<Person> Children { get; } = new();
    public Household? HouseholdRef { get; set; }
    public decimal MonthlyGrossIncome { get; private set; }
    public decimal Savings { get; private set; }
    public List<HousingUnit> OwnedUnits { get; } = new();
    public bool IsInHousehold => Partner != null || Children.Any();
    public bool IsDead { get; private set; }
    private readonly Random _rng;
    // Fast individuell produktivitets-/talentkomponent (lognormal trekkes én gang)
    private readonly decimal _baseIncomeTalent; // real månedslønn ved alder 30 referanse (før alder multiplikator)
    private decimal _ageIncomeMultiplier; // avhengig av alder & status
    private bool _needsIncomeRecalc = true; // trigges ved pensjon, aldersskifte etc
    // Tvangssalg / insolvens sporing
    public int ConsecutiveNegativeSavingsMonths { get; internal set; } = 0;
    public bool FlaggedForForcedSale { get; internal set; } = false;

    public Person(int id, int ageMonths, Random rng)
    {
        Id = id;
        AgeMonths = ageMonths;
        _rng = rng;
        EmploymentStatus = EmploymentStatus.Employed;
        LifeStage = InferLifeStage();
        _baseIncomeTalent = DrawBaseTalent();
        _ageIncomeMultiplier = ComputeAgeMultiplier();
        RecomputeMonthlyIncome(initial:true);
        Savings = _rng.Next(50_000, 300_000);
    }
    // (HouseholdRef property declared above)

    private decimal DrawBaseTalent()
    {
        // Lognormal trekk én gang pr person (real basis ved referanse-alder)
        double u1 = 1.0 - _rng.NextDouble();
        double u2 = 1.0 - _rng.NextDouble();
        double randStdNormal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
        double logMean = Math.Log(550_000d / 12d) - 0.5 * 0.35 * 0.35;
        double logStd = 0.35;
        double logValue = logMean + logStd * randStdNormal;
        double baseMonthly = Math.Exp(logValue); // nominell ved start (vi behandler som real baseline =1)
        if (baseMonthly > 300_000d) baseMonthly = 300_000d;
        if (baseMonthly < 15_000d) baseMonthly = 15_000d;
        return (decimal)baseMonthly;
    }

    private decimal ComputeAgeMultiplier()
    {
        int ageYears = AgeMonths / 12;
        if (ageYears < 18) return 0m;
        double ageMultiplier;
        if (ageYears < 22) ageMultiplier = 0.6 + 0.02 * (ageYears - 16); // 16-21
        else if (ageYears <= 40) ageMultiplier = 1.0 + 0.03 * (ageYears - 22);
        else if (ageYears <= 55) ageMultiplier = 1.54 - 0.01 * (ageYears - 40);
        else if (ageYears < 62) ageMultiplier = 1.39 - 0.02 * (ageYears - 55);
        else ageMultiplier = 1.20; // pre-pensjon plateau

        if (EmploymentStatus == EmploymentStatus.Retired)
        {
            // Pensjon: ca 55% av topp (bruk min for å unngå superhøy multiplikator)
            ageMultiplier = Math.Min(ageMultiplier, 1.3) * 0.55;
        }
        return (decimal)ageMultiplier;
    }

    private void RecomputeMonthlyIncome(bool initial=false)
    {
        // midlertidig setter MonthlyGrossIncome = base * age (markedsindekser justeres i MonthTick)
        MonthlyGrossIncome = _baseIncomeTalent * _ageIncomeMultiplier;
    }

    private LifeStage InferLifeStage()
    {
        var ageYears = AgeMonths / 12;
        if (EmploymentStatus == EmploymentStatus.Retired) return LifeStage.Retired;
        if (ageYears < 30 && Partner == null) return LifeStage.YoungSingle;
        if (Partner != null && Children.Count == 0 && ageYears < 40) return LifeStage.CoupleNoKids;
        if (Children.Count > 0 && ageYears < 60) return LifeStage.FamilyWithKids;
        if (Children.Count == 0 && ageYears >= 55 && ageYears < 67) return LifeStage.EmptyNest;
        return LifeStage.Retired;
    }

    public void MonthTick(HousingMarket market)
    {
        AgeMonths++;
        // Pensjon
        if (EmploymentStatus != EmploymentStatus.Retired && AgeMonths / 12 >= 67)
        {
            EmploymentStatus = EmploymentStatus.Retired;
            _needsIncomeRecalc = true;
        }
        // Unemployment benefit: hvis arbeidsledig brukes redusert faktor (ca 55% av base*age uten produktivitetsmultiplikator over real?)
        // Vi beholder samme formel men justerer age multiplier midlertidig via status.
        // Hvis ny årsalder (første måned etter bursdag) eller pensjon switch -> oppdatere aldersmultiplikator
        if (AgeMonths % 12 == 1) _needsIncomeRecalc = true;
        if (_needsIncomeRecalc)
        {
            _ageIncomeMultiplier = ComputeAgeMultiplier();
            _needsIncomeRecalc = false;
        }
        // Reberegn nominell månedslønn ut fra real basis * produktivitet * CPI
        var nominalFactor = market.ProductivityIndex * market.CpiIndex;
        MonthlyGrossIncome = _baseIncomeTalent * _ageIncomeMultiplier * nominalFactor;
        if (EmploymentStatus == EmploymentStatus.Unemployed)
        {
            // Arbeidsledighetstrygd: 60% av beregnet lønn, men ikke under et minstenivå.
            MonthlyGrossIncome = Math.Max(15_000m, MonthlyGrossIncome * 0.60m);
        }

        // Oppdater livsstadium
        LifeStage = InferLifeStage();

    // Tjene inntekt (etter skatt forenklet)
    var income = MonthlyGrossIncome * 0.70m;
        Savings += income;
    // Track negative savings run (etter inntekt, før boligkost justeringer i market fullføres)
    if (Savings < 0) ConsecutiveNegativeSavingsMonths++; else ConsecutiveNegativeSavingsMonths = 0;

        // Boligbehov logikk veldig forenklet
        EvaluateHousingNeed(market);

        // Små sjanser for livshendelser
        TryPartnering(market);
        TryChildren(market);
        TrySeparation();

        // Dødelighet (enkelt aldersavhengig sannsyn pr måned)
        TryMortality();
    }

    private void EvaluateHousingNeed(HousingMarket market)
    {
        // Hvis i husholdning: kun laveste id tar beslutningen.
        if (HouseholdRef != null && HouseholdRef.Members.Min(m => m.Id) != Id) return;

        bool owns = HouseholdRef != null ? HouseholdRef.PrimaryOwnedUnit != null : OwnedUnits.Any();
        bool rents = HouseholdRef != null ? HouseholdRef.RentedUnit != null : false;
        decimal availableSavings = HouseholdRef != null ? HouseholdRef.Savings : Savings;

        if (!owns)
        {
            var affordable = market.Units.Where(u => u.ForSale && u.Price < availableSavings * 4.5m);
            var best = affordable.OrderByDescending(ScoreUnit).ThenBy(u => u.Price).FirstOrDefault();
            if (best != null)
            {
                BuyUnit(best);
                if (HouseholdRef != null) HouseholdRef.AssignOwnedUnit(best);
            }
            if (!rents)
            {
                var rental = market.Units.Where(u => u.ForRent && u.Tenant == null)
                    .OrderByDescending(ScoreUnit)
                    .FirstOrDefault();
                if (rental != null)
                {
                    rental.Tenant = this;
                    if (HouseholdRef != null) HouseholdRef.AssignRentedUnit(rental);
                }
            }
        }

        if (HouseholdRef?.PrimaryOwnedUnit == null && OwnedUnits.Count == 0)
        {
            // Ingen eierskap etablert denne runden, avslutt.
            return;
        }
        var current = HouseholdRef?.PrimaryOwnedUnit ?? OwnedUnits[0];
        // Oppgrader hvis familie trenger mer plass
        if (LifeStage == LifeStage.FamilyWithKids && current.Bedrooms < Math.Min(5, Children.Count + 2))
        {
            var target = market.Units.Where(u => u.ForSale && u.Bedrooms >= Children.Count + 2 && u.Price < availableSavings + current.Price * 1.3m)
                .OrderByDescending(ScoreUnit)
                .ThenBy(u => u.Price)
                .FirstOrDefault();
            if (target != null)
            {
                SellUnit(current);
                BuyUnit(target);
                if (HouseholdRef != null) HouseholdRef.AssignOwnedUnit(target);
                return;
            }
        }

        // Nedskalere etter pensjon / tomt rede
        if ((LifeStage == LifeStage.Retired || LifeStage == LifeStage.EmptyNest) && current.Bedrooms > 3 && _rng.NextDouble() < 0.015)
        {
            SellUnit(current);
            if (HouseholdRef != null) HouseholdRef.AssignOwnedUnit(null!);
        }
    }
    private double ScoreUnit(HousingUnit u)
    {
        double score = 0;
        // Basert på livsstadium vekter vi features
        switch (LifeStage)
        {
            case LifeStage.YoungSingle:
                score += (5 - Math.Min(5, u.DistanceToJobCenterKm)) * 2; // nær jobb
                score += u.Bedrooms == 1 ? 3 : (u.Bedrooms == 2 ? 1 : -2);
                break;
            case LifeStage.CoupleNoKids:
                score += (5 - Math.Min(5, u.DistanceToJobCenterKm)) * 1.5;
                score += u.Bedrooms >= 2 ? 2 : -3;
                score += u.HasParking ? 1.5 : 0;
                break;
            case LifeStage.FamilyWithKids:
                score += (3 - Math.Min(3, u.DistanceToKindergartenKm)) * 3; // nær barnehage
                score += u.Bedrooms * 1.2;
                if (u.HasGarden) score += 4;
                if (u.HasParking) score += 1.5;
                break;
            case LifeStage.EmptyNest:
                score += (5 - Math.Min(5, u.DistanceToJobCenterKm));
                score += u.Bedrooms <= 3 ? 2 : -1; // mindre er ok
                if (u.HasGarden) score += 1;
                break;
            case LifeStage.Retired:
                score += (5 - Math.Min(5, u.DistanceToJobCenterKm)) * 0.5;
                score += (3 - Math.Min(3, u.DistanceToKindergartenKm)) * 0.5; // nær service
                score += u.Bedrooms <= 3 ? 2 : -2;
                if (u.HasGarden) score += 0.5;
                break;
        }
        // Prisstraff (billigere gir høyere netto score)
        score -= (double)(u.Price / 1_000_000m) * 0.8;
        return score;
    }

    private void BuyUnit(HousingUnit unit)
    {
        if (!unit.ForSale) return;
        // enkel finansiering: Krever 15% egenkapital
        var equityNeeded = unit.Price * 0.15m;
        if (Savings < equityNeeded) return;
        Savings -= equityNeeded;
        var mortgage = new Mortgage(unit.Price - equityNeeded, unit.Price, interestRate: unit.Market.CurrentInterestRate);
        unit.ForSale = false;
        unit.Owner = this;
        unit.Mortgage = mortgage;
        OwnedUnits.Add(unit);
    }

    private void SellUnit(HousingUnit unit)
    {
        if (!OwnedUnits.Contains(unit)) return;
        // Realiser gevinst
        var salePrice = unit.Price;
        Savings += salePrice - (unit.Mortgage?.PrincipalRemaining ?? 0m);
        unit.Owner = null;
        unit.Mortgage = null;
        unit.ForSale = true;
        OwnedUnits.Remove(unit);
    }

    public void AdjustSavings(decimal delta) => Savings += delta;

    // Historisk seeding hjelpere
    internal void ScaleMonthlyIncome(decimal factor) { /* Ikke brukt lenger (legacy). */ }
    internal void ForcePartner(Person other)
    {
        if (IsDead || other.IsDead) return;
        if (Partner != null || other.Partner != null) return;
        Partner = other;
        other.Partner = this;
    }

    private void TryPartnering(HousingMarket market)
    {
        if (Partner != null) return;
        var ageYears = AgeMonths / 12;
        if (ageYears < 23 || ageYears > 55) return;
        if (_rng.NextDouble() < 0.002) // lav sannsynlighet per måned
        {
            // Finn en annen singel
            var candidate = market.Persons.Where(p => p != this && p.Partner == null && Math.Abs(p.AgeMonths - AgeMonths) < 60).OrderBy(_ => _rng.Next()).FirstOrDefault();
            if (candidate != null)
            {
                Partner = candidate;
                candidate.Partner = this;
            }
        }
    }

    private void TryChildren(HousingMarket market)
    {
        if (Partner == null) return;
        var ageYears = AgeMonths / 12;
        if (ageYears < 25 || ageYears > 45) return;
        if (_rng.NextDouble() < 0.01)
        {
            // Opprett faktisk barn som en Person i markedet (age 0)
            var child = market.CreateChildPerson(_rng);
            Children.Add(child);
            if (Partner != null)
            {
                Partner.Children.Add(child);
            }
        }
    }

    private void TrySeparation()
    {
        if (Partner == null) return;
        if (_rng.NextDouble() < 0.0008)
        {
            Partner.Partner = null;
            Partner = null;
        }
    }

    private void TryMortality()
    {
        if (IsDead) return;
        int ageYears = AgeMonths / 12;
        double p = ageYears switch
        {
            < 50 => 0.00001,
            < 60 => 0.00005,
            < 70 => 0.0002,
            < 80 => 0.0008,
            < 90 => 0.002,
            < 100 => 0.005,
            _ => 0.01
        };
        if (_rng.NextDouble() < p)
        {
            IsDead = true;
        }
    }
}

public class HousingUnit
{
    public int Id { get; }
    public string Address { get; }
    public int Bedrooms { get; set; }
    public decimal Price { get; set; }
    public bool ForSale { get; set; }
    public bool ForRent { get; set; }
    public decimal? MonthlyRent { get; set; }
    public Person? Tenant { get; set; }
    public Person? Owner { get; set; }
    public Mortgage? Mortgage { get; set; }
    public HousingMarket Market { get; }
    public bool HasGarden { get; }
    public bool HasParking { get; }
    public double DistanceToJobCenterKm { get; }
    public double DistanceToKindergartenKm { get; }

    public HousingUnit(int id, string address, int bedrooms, decimal price, HousingMarket market,
        bool hasGarden, bool hasParking, double distJob, double distKinder,
        bool forRent = false, decimal? monthlyRent = null)
    {
        Id = id;
        Address = address;
        Bedrooms = bedrooms;
        Price = price;
        ForSale = true;
        ForRent = forRent;
        MonthlyRent = monthlyRent;
        Market = market;
        HasGarden = hasGarden;
        HasParking = hasParking;
        DistanceToJobCenterKm = distJob;
        DistanceToKindergartenKm = distKinder;
    }
}

public class Mortgage
{
    public decimal PrincipalRemaining { get; private set; }
    public decimal OriginalPrice { get; }
    public decimal InterestRate { get; private set; }
    public int TermMonths { get; } = 300; // 25 år

    public Mortgage(decimal principal, decimal originalPrice, decimal interestRate)
    {
        PrincipalRemaining = principal;
        OriginalPrice = originalPrice;
        InterestRate = interestRate;
    }

    public decimal MonthTick(decimal newRate)
    {
        InterestRate = newRate;
        if (PrincipalRemaining <= 0) return 0m;
        var interest = PrincipalRemaining * (InterestRate / 12m);
        var principalPayment = PrincipalRemaining / TermMonths;
        var total = interest + principalPayment;
        PrincipalRemaining = Math.Max(0, PrincipalRemaining - principalPayment);
        return total;
    }
}
