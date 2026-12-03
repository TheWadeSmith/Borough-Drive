// Every career price, rate and threshold in one place. Money is integer cents.
// See Docs/Development/Economy and Progression Plan.md §7 for where each value is used.
public static class CareerEconomy
{
    // Live today: offers, pay, estimate, speed bonus, tips and police fines.
    public const int FoodBase=310, RideBase=390;
    public const float FoodPerMetre=1.12f, RidePerMetre=1.12f;
    public const float RouteMinMetres=35, RouteMaxMetres=2000;
    // The estimate allows EstimateSpeed m/s over route plus approach, and EstimatePad seconds for handling.
    public const float EstimatePad=65, EstimateSpeed=6;
    public const float SpeedBonusMax=.6f;
    public const float TipPremium=.30f, TipBudget=.09f;
    public const float PremiumChanceLow=.12f, PremiumChanceHigh=.78f;
    public const int FineMinor=2500, FinePursuit=6500;
    public const int ReviewWindow=6;
    public const float StartRating=4;

    // Campaign start (Phase 1). Free play keeps its existing balance; a new Free play account starts at 0.
    public const int StartBalance=15000;
    // The car Campaign and Free play drive until the dealer ships: the Sedan, the game's default car (DriveCar.SportModel).
    public const int CareerCarModel=0;

    public static int FoodPay(float metres)=>UnityEngine.Mathf.RoundToInt(FoodBase+metres*FoodPerMetre);
    public static int RidePay(float metres)=>UnityEngine.Mathf.RoundToInt(RideBase+metres*RidePerMetre);
    public static float Estimate(float metres,float approach)=>EstimatePad+(metres+approach)/EstimateSpeed;
    public static float PremiumChance(float rating)=>UnityEngine.Mathf.Lerp(PremiumChanceLow,PremiumChanceHigh,(rating-1)/4);

    // Parcel and cargo tuning.
    public const int PackageBase=450;
    public const float PackagePerMetre=1.25f;
    public const float FragileMult=1.4f, SturdyMult=.9f, PremiumRideMult=1.5f, VipMult=2;
    public const float StackExtraPay=.10f;
    public const float CargoForgiveDv=3.5f;
    public const float CargoKFragile=1.2f, CargoKStandard=.6f, CargoKSturdy=.3f;
    public const float CargoFullPay=90, CargoZeroPay=20, CargoNoTip=70;
    public static int PackagePay(float metres, CargoType type)
    {
        float multiplier=type==CargoType.Fragile?FragileMult:type==CargoType.Sturdy?SturdyMult:1;
        return UnityEngine.Mathf.RoundToInt((PackageBase+metres*PackagePerMetre)*multiplier);
    }
    public static float CargoImpactBasis(float impact)=>UnityEngine.Mathf.Max(0,impact*impact-CargoForgiveDv*CargoForgiveDv);
    public static float CargoFactor(CargoType type)=>type==CargoType.Fragile?CargoKFragile:type==CargoType.Sturdy?CargoKSturdy:CargoKStandard;
    public static float CargoLoss(float impact,CargoType type,bool responsible)
    {
        return CargoFactor(type)*CargoImpactBasis(impact)*(responsible?1:.5f);
    }
    public static float CargoPay(float condition)=>UnityEngine.Mathf.InverseLerp(CargoZeroPay,CargoFullPay,condition);
    public const int WeekDays=7;
    public const int RentRoom=20000, RentApartment=30000, RentHouse=50000;
    public const int InsuranceNone=0, InsuranceBasic=9000, InsuranceFull=16000;
    public const int BasicDeductible=5000, FullDeductible=2500;
    public const float BasicShare=.50f, FullShare=.85f;
    public const float ClaimSurcharge=.10f, ClaimSurchargeCap=.50f;
    public const int ClaimMin=20000;
    public const int StarterLoan=15000, StarterLoanWeeks=12;
    public const int RepairPerPoint=250, FlatTire=3500, WreckRepair=60000;
    public const float RoadsideMult=1.5f;
    public const int TowNear=4000, TowFar=7500;
    public const float TowNearRadius=500;
    public const int Impound=25000, InjuryCitation=20000, EmsFee=15000, MissedEmsFine=30000, NoYield=9000, Hospital=12000;
    public const float EmsInjuryDv=5, EmsCriticalDv=13, EmsInjuryHealth=70;
    public const float EmsCallWindow=120;
    public const int EmsDowngradeShifts=2;
    public const float EmsDowngradePremiumChance=0;
    public const float OfferLifetime=90;
    public const float DealerDown=.20f, LoanMarkup=1.10f;
    public const int LoanWeeks=20;
    public const float TradeDepreciation=.75f, WreckSalvage=.20f, UpgradeResale=.50f;
    // Upgrade prices for tuning level 3 "Street" and level 4 "Sport", in CarTuning.Setting order:
    // EngineTorque, SteeringLock, RearGrip, BrakeForce, Suspension.
    public static readonly int[] UpgradeStreet={50000,20000,30000,25000,30000};
    public static readonly int[] UpgradeSport={120000,45000,70000,60000,70000};
    public const int PaintPrice=15000, PremiumPaintPrice=40000, WheelsPrice=35000, TintPrice=12000, LiveryPrice=20000;
    public const float LateFee=.05f;
    public const int LateFeeCap=5000, CreditFloor=-100000;
    public const float LimpPatch=25;
    public const float AssistShare=.20f;

    // One reputation per player. Points per settled job and incident; reputation never drops below 0.
    public static readonly int[] RepStars={-3,0,0,1,2,3};
    public const int RepCitation=-5, RepArrest=-15, RepMissedEms=-20;
    public static readonly string[] TierNames={"Rookie","Courier","Driver","Pro","Elite"};
    public static readonly int[] TierPoints={0,40,150,400,900};
    // A rating gate of 0 means the tier has none. Gates apply to premium offers only.
    public static readonly float[] TierRatingGate={0,0,3.5f,4,4.5f};
    public static int Tier(int reputation){int tier=0;while(tier+1<TierPoints.Length&&reputation>=TierPoints[tier+1])tier++;return tier;}
}
