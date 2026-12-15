using System;
using System.Collections.Generic;

namespace MeowChan.Boards.Base;

internal sealed record ObservedCatalogPages(int LastPage, IReadOnlySet<string> LastPageThreads, DateTimeOffset ObservedAtUtc);
internal sealed record ThreadEndgame(int LastPage, DateTimeOffset ObservedAtUtc);
