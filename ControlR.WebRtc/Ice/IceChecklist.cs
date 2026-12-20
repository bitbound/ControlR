namespace ControlR.WebRtc.Ice;

// The ordered candidate pairs of one data stream with their states, the valid list, the
// triggered-check queue, and the check selection of RFC 8445 section 6.1.4.2. The M2 stack runs
// one checklist per session because the data session is a single one-component data stream, so
// the checklist-set round robin and the cross-checklist parts of the foundation unfreeze reduce
// to this checklist alone.
public sealed class IceChecklist
{
  // RFC 8445 section 6.1.2.5: the default cap of candidate pairs in the checklist set.
  public const int DefaultPairCountLimit = 100;

  private readonly int _pairCountLimit;
  private readonly List<IceCandidatePair> _pairs = [];
  private readonly Queue<IceCandidatePair> _triggered = new();
  private readonly List<IceCandidatePair> _validPairs = [];

  public IceChecklist(int pairCountLimit = DefaultPairCountLimit)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(pairCountLimit, 1);
    _pairCountLimit = pairCountLimit;
  }

  public IReadOnlyList<IceCandidatePair> Pairs => _pairs;
  public IceChecklistState State { get; private set; } = IceChecklistState.Running;
  public IReadOnlyList<IceCandidatePair> ValidPairs => _validPairs;

  // RFC 8445 section 6.1.2.2 forms pairs within component and address family and never pairs a
  // link-local candidate with a non-link-local one. Section 6.1.2.4 prunes a pair whose local
  // candidates share a base and whose remote candidates are identical, keeping the higher
  // priority, and section 6.1.2.5 caps the total, discarding the lowest priorities.
  public static IReadOnlyList<IceCandidatePair> FormPairs(IReadOnlyList<IceCandidate> local, IReadOnlyList<IceCandidate> remote, IceRole localRole, int pairCountLimit = DefaultPairCountLimit)
  {
    ArgumentNullException.ThrowIfNull(local);
    ArgumentNullException.ThrowIfNull(remote);
    ArgumentOutOfRangeException.ThrowIfLessThan(pairCountLimit, 1);
    var formed = new List<IceCandidatePair>();
    foreach (var localCandidate in local)
    {
      foreach (var remoteCandidate in remote)
      {
        if (localCandidate.ComponentId != remoteCandidate.ComponentId
            || localCandidate.Address.AddressFamily != remoteCandidate.Address.AddressFamily
            || localCandidate.Address.IsIPv6LinkLocal != remoteCandidate.Address.IsIPv6LinkLocal)
        {
          continue;
        }

        formed.Add(new IceCandidatePair(localCandidate, remoteCandidate, localRole));
      }
    }

    return formed
        .GroupBy(static pair => (pair.BaseEndPoint, pair.Remote.EndPoint, pair.Local.ComponentId))
        .Select(static group => group.MaxBy(static pair => pair.Priority)!)
        .OrderByDescending(static pair => pair.Priority)
        .Take(pairCountLimit)
        .ToArray();
  }

  // RFC 8445 section 6.1.2.5 discards the lowest priorities once the cap is reached. The stored
  // instance of an equal pair is kept so references elsewhere stay valid. A pair that is itself
  // discarded at the cap comes back null, so callers never check a pair outside the checklist.
  public IceCandidatePair? AddPair(IceCandidatePair pair)
  {
    ArgumentNullException.ThrowIfNull(pair);
    var existing = FindPair(pair);
    if (existing is not null)
    {
      return existing;
    }

    _pairs.Add(pair);
    _pairs.Sort(static (first, second) => second.Priority.CompareTo(first.Priority));
    while (_pairs.Count > _pairCountLimit)
    {
      _pairs.RemoveAt(_pairs.Count - 1);
    }

    return FindPair(pair);
  }

  // RFC 8445 section 7.2.5.3.2: a valid pair enters the valid list with the nominated flag
  // false. An equal pair already listed is kept as is.
  public IceCandidatePair AddValidPair(IceCandidatePair pair)
  {
    ArgumentNullException.ThrowIfNull(pair);
    foreach (var listed in _validPairs)
    {
      if (listed.Equals(pair))
      {
        return listed;
      }
    }

    _validPairs.Add(pair);
    return pair;
  }

  // RFC 8445 section 7.3.1.4: enqueue if not already present and move the pair to Waiting so a
  // new check fires for it at the next opportunity.
  public void EnqueueTriggered(IceCandidatePair pair)
  {
    ArgumentNullException.ThrowIfNull(pair);
    foreach (var queued in _triggered)
    {
      if (queued.Equals(pair))
      {
        return;
      }
    }

    pair.State = IceCandidatePairState.Waiting;
    _triggered.Enqueue(pair);
  }

  // RFC 8445 section 7.2.5.3.4 with 7.3.1.5: a failed nomination check fails the checklist
  // outright, not only after the other checks reach a terminal state.
  public void Fail()
  {
    if (State == IceChecklistState.Running)
    {
      State = IceChecklistState.Failed;
    }
  }

  public IceCandidatePair? FindPair(IceCandidatePair probe)
  {
    ArgumentNullException.ThrowIfNull(probe);
    foreach (var pair in _pairs)
    {
      if (pair.Equals(probe))
      {
        return pair;
      }
    }

    return null;
  }

  public bool HasPendingWork()
  {
    return _triggered.Count > 0 || _pairs.Any(static pair => pair.State is IceCandidatePairState.Waiting or IceCandidatePairState.Frozen or IceCandidatePairState.InProgress);
  }

  // RFC 8445 section 8.1.2: once a pair of a component has been nominated, the other pairs of
  // that component leave the checklist and the triggered-check queue. The nominated pair itself
  // is kept so inbound checks for it still resolve to the Succeeded state instead of forming a
  // fresh pair and re-triggering, a narrowing of the section's literal "all candidate pairs".
  // The removed pairs come back so the caller can cancel their in-progress transactions.
  public IReadOnlyList<IceCandidatePair> PruneComponent(int componentId, IceCandidatePair nominated)
  {
    ArgumentNullException.ThrowIfNull(nominated);

    bool IsPruned(IceCandidatePair pair)
    {
      return pair.Local.ComponentId == componentId && !pair.Equals(nominated);
    }

    var removed = _pairs.Where(IsPruned).ToArray();
    _pairs.RemoveAll(IsPruned);

    var kept = _triggered.Where(pair => !IsPruned(pair)).ToArray();
    _triggered.Clear();
    foreach (var pair in kept)
    {
      _triggered.Enqueue(pair);
    }

    return removed;
  }

  public void RemoveValidPair(IceCandidatePair pair)
  {
    ArgumentNullException.ThrowIfNull(pair);
    _validPairs.RemoveAll(pair.Equals);
  }

  // Replays the triggered-check order of an earlier checklist after a rebuild.
  public void RequeueTriggeredFrom(IceChecklist other)
  {
    ArgumentNullException.ThrowIfNull(other);
    foreach (var pair in other._triggered)
    {
      var stored = FindPair(pair);
      if (stored is not null)
      {
        EnqueueTriggered(stored);
      }
    }
  }

  // RFC 8445 section 6.1.2.6 starts the topmost pair of each foundation Waiting, and RFC 8838
  // section 12 gives a pair formed later by a trickled candidate the same state when its
  // foundation has a Succeeded pair. Every other new pair starts Frozen.
  public void SetInitialPairStates(IceChecklist previous)
  {
    ArgumentNullException.ThrowIfNull(previous);
    foreach (var pair in _pairs)
    {
      if (previous.FindPair(pair) is not null)
      {
        continue;
      }

      // The topmost pair has the lowest component id and then the highest priority.
      var topmost = !_pairs.Any(other => other.Foundation == pair.Foundation
          && (other.Local.ComponentId < pair.Local.ComponentId
              || (other.Local.ComponentId == pair.Local.ComponentId && other.Priority > pair.Priority)));
      var succeeded = _pairs.Any(other => other.Foundation == pair.Foundation && other.State == IceCandidatePairState.Succeeded);
      pair.State = topmost || succeeded ? IceCandidatePairState.Waiting : IceCandidatePairState.Frozen;
    }
  }

  // The scheduling of RFC 8445 section 6.1.4.2: the triggered-check queue first, then the
  // foundation unfreeze of step 2, then the highest-priority waiting pair with the lowest
  // component id winning ties. The chosen pair moves to In-Progress.
  public IceCandidatePair? TakeNextCheck()
  {
    if (_triggered.Count > 0)
    {
      var triggered = _triggered.Dequeue();
      triggered.State = IceCandidatePairState.InProgress;
      return triggered;
    }

    if (!_pairs.Any(static pair => pair.State == IceCandidatePairState.Waiting))
    {
      foreach (var pair in _pairs)
      {
        if (pair.State != IceCandidatePairState.Frozen)
        {
          continue;
        }

        if (!_pairs.Any(other => other.Foundation == pair.Foundation
            && other.State is IceCandidatePairState.Waiting or IceCandidatePairState.InProgress))
        {
          pair.State = IceCandidatePairState.Waiting;
        }
      }
    }

    var next = _pairs
        .Where(static pair => pair.State == IceCandidatePairState.Waiting)
        .OrderByDescending(static pair => pair.Priority)
        .ThenBy(static pair => pair.Local.ComponentId)
        .FirstOrDefault();
    if (next is not null)
    {
      next.State = IceCandidatePairState.InProgress;
    }

    return next;
  }

  // RFC 8445 section 7.2.5.3.3: a successful check unfreezes the other frozen pairs sharing its
  // foundation.
  public void UnfreezeFoundation(string foundation)
  {
    ArgumentNullException.ThrowIfNull(foundation);
    foreach (var pair in _pairs)
    {
      if (pair.State == IceCandidatePairState.Frozen && pair.Foundation == foundation)
      {
        pair.State = IceCandidatePairState.Waiting;
      }
    }
  }

  // RFC 8445 section 7.2.5.4 with section 6.1.2.1: failure once every pair is terminal and some
  // component has no valid pair, completion once every component has a nominated valid pair.
  // The section 7.2.5.4 word "Succeeded" for the checklist is read as the section 6.1.2.1
  // Completed state, which is the state the rest of section 8 defines.
  public void UpdateState()
  {
    if (State != IceChecklistState.Running)
    {
      return;
    }

    var components = _pairs.Select(static pair => pair.Local.ComponentId).Distinct().ToArray();
    if (components.Length > 0 && components.All(HasNominatedValidPair))
    {
      State = IceChecklistState.Completed;
      return;
    }

    if (!components.All(HasValidPair) && _pairs.All(static pair => pair.State is IceCandidatePairState.Failed or IceCandidatePairState.Succeeded))
    {
      State = IceChecklistState.Failed;
    }
  }

  private bool HasNominatedValidPair(int componentId)
  {
    return _validPairs.Any(pair => pair.Nominated && pair.Local.ComponentId == componentId);
  }

  private bool HasValidPair(int componentId)
  {
    return _validPairs.Any(pair => pair.Local.ComponentId == componentId);
  }
}
