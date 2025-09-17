namespace boligsimulator.Core;

public class Household
{
    public int Id { get; }
    public List<Person> Members { get; } = new();
    public HousingUnit? PrimaryOwnedUnit { get; private set; }
    public HousingUnit? RentedUnit { get; private set; }

    public decimal Savings => Members.Sum(m => m.Savings);

    public Household(int id, IEnumerable<Person> members)
    {
        Id = id;
        foreach (var m in members)
        {
            Members.Add(m);
        }
    }

    public LifeStage DominantLifeStage => Members.Select(m => m.LifeStage)
        .OrderByDescending(ls => Members.Count(m => m.LifeStage == ls)).FirstOrDefault();

    public int TotalChildren => Members.Sum(m => m.Children.Count);

    public decimal MonthlyGrossIncome => Members.Sum(m => m.MonthlyGrossIncome);

    public void AssignOwnedUnit(HousingUnit unit)
    {
        PrimaryOwnedUnit = unit;
        RentedUnit = null;
    }

    public void AssignRentedUnit(HousingUnit unit)
    {
        RentedUnit = unit;
        PrimaryOwnedUnit = null;
    }

    public int NeededBedrooms()
    {
        int adults = Members.Count(m => m.Partner != null || m.AgeMonths/12 >= 18);
        int kids = TotalChildren;
        return Math.Clamp( (adults + 1) + kids, 1, 6);
    }
}
