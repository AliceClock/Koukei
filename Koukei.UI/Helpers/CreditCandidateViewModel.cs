using System.Linq;
using Koukei.Application.Models;

namespace Koukei.UI.Helpers;

public sealed class CreditCandidateViewModel(MediaCreditPersonCandidate candidate)
{
    public MediaCreditPersonCandidate Candidate { get; } = candidate;
    public string Name => Candidate.Name;
    public string? ImagePath => Candidate.ImagePath;
    public string Description => string.Join(" · ", new[] { MediaCreditsText.Count(Candidate.WorkCount),
        string.Join(" / ", Candidate.Works), string.Join(" / ", Candidate.Identities) }.Where(x => x.Length > 0));
}

