namespace ServiceLib.Models.Dto;

[Serializable]
public sealed class AutoSelectCandidate
{
    public string IndexId { get; init; } = string.Empty;
    public string Remarks { get; init; } = string.Empty;
    public ECoreType CoreType { get; init; }
    public int Delay { get; init; }
    public decimal Speed { get; init; }
    public double Score { get; set; }
}

[Serializable]
public sealed class AutoSelectResult
{
    public List<AutoSelectCandidate> Ranked { get; init; } = [];
    public List<string> UnavailableIds { get; init; } = [];
    public int ReachableCount { get; init; }
    public int TestedCount { get; init; }
    public int NextScanCursor { get; init; }
    public bool DirectInternetAvailable { get; init; }
    public decimal DirectSpeed { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;

    public AutoSelectCandidate? Best => Ranked.FirstOrDefault();
}

[Serializable]
public sealed class AutoSelectHealthResult
{
    public int HealthyCount { get; init; }
    public int TotalCount { get; init; }
    public bool DirectInternetAvailable { get; init; }
    public List<string> UnavailableIds { get; init; } = [];
}
