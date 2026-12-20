using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class AIModelInfo
    {
        public AIModelInfo(string id, string defaultEffort = null, IEnumerable<string> efforts = null)
        {
            Id = id;
            DefaultEffort = defaultEffort;
            Efforts = Array.AsReadOnly(efforts?.ToArray() ?? Array.Empty<string>());
        }

        public string Id { get; }
        public string DefaultEffort { get; }
        public IReadOnlyList<string> Efforts { get; }
    }

    internal sealed class AIModelCatalog
    {
        public AIModelCatalog(IEnumerable<AIModelInfo> models)
        {
            Models = Array.AsReadOnly(models.ToArray());
        }

        public IReadOnlyList<AIModelInfo> Models { get; }
    }

    internal interface IAIModelCatalogSource
    {
        IReadOnlyList<string> Efforts { get; }
        AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation);
    }
}
