using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;

namespace LlamaShepherd.App.ViewModels;

/// <summary>A file to choose, or none.</summary>
public sealed record FileChoice(string Name, string? Path)
{
    public static FileChoice None { get; } = new("–", null);
}

/// <summary>The settings of the selected model, except for the devices.</summary>
public sealed partial class ProfileEditorViewModel : ObservableObject
{
    private bool _loading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRadiance), nameof(IsLlamaCpp))]
    private string _engine = Core.Launch.Engine.LlamaCpp;

    [ObservableProperty] private int _contextSize = 32768;
    [ObservableProperty] private int _contextMaximum = 262144;
    [ObservableProperty] private string _cacheTypeK = "q8_0";
    [ObservableProperty] private string _cacheTypeV = "q8_0";
    [ObservableProperty] private string _flashAttention = "on";
    [ObservableProperty] private bool _kvOffload = true;
    [ObservableProperty] private int _batchSize = 1024;
    [ObservableProperty] private int _uBatchSize = 256;
    [ObservableProperty] private int _parallel = 1;
    [ObservableProperty] private bool _kvUnified;

    [ObservableProperty] private string _splitMode = "layer";
    [ObservableProperty] private bool _automaticSplit = true;
    [ObservableProperty] private bool _allGpuLayers = true;
    [ObservableProperty] private int _gpuLayers = 99;
    [ObservableProperty] private int _layerMaximum = 100;
    [ObservableProperty] private int _cpuMoeLayers;
    [ObservableProperty] private bool _isMoe;
    [ObservableProperty] private string _loadMode = "auto";
    [ObservableProperty] private int _threads = 12;

    [ObservableProperty] private IReadOnlyList<FileChoice> _mmprojChoices = [FileChoice.None];
    [ObservableProperty] private FileChoice? _mmproj = FileChoice.None;
    [ObservableProperty] private bool _mmprojOffload = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSpeculation))]
    private string _specType = SpeculativeType.None;

    [ObservableProperty] private IReadOnlyList<FileChoice> _draftChoices = [FileChoice.None];
    [ObservableProperty] private FileChoice? _draft = FileChoice.None;
    [ObservableProperty] private int _specNMax = 2;
    [ObservableProperty] private string _draftCacheTypeK = "q4_0";
    [ObservableProperty] private string _draftCacheTypeV = "q4_0";

    [ObservableProperty] private double _temperature = 1.0;
    [ObservableProperty] private int _topK = 20;
    [ObservableProperty] private double _topP = 0.95;
    [ObservableProperty] private double _repeatPenalty = 1.0;
    [ObservableProperty] private double _presencePenalty;

    [ObservableProperty] private string _reasoning = "on";
    [ObservableProperty] private string _reasoningEffort = "default";
    [ObservableProperty] private bool _reasoningPreserve = true;

    [ObservableProperty] private string _host = "127.0.0.1";
    [ObservableProperty] private int _port = 8080;
    [ObservableProperty] private string _alias = "";
    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private bool _metrics = true;
    [ObservableProperty] private int _cacheReuse = 256;
    [ObservableProperty] private int _cacheRamMiB = 8192;
    [ObservableProperty] private int _checkpointMinStep = 1024;
    [ObservableProperty] private string _extraArguments = "";
    [ObservableProperty] private string _radianceYaml = "";

    public bool IsRadiance => Engine == Core.Launch.Engine.Radiance;

    /// <summary>The settings that only llama.cpp knows can be changed.</summary>
    public bool IsLlamaCpp => !IsRadiance;

    public IReadOnlyList<string> Engines => Core.Launch.Engine.All;

    public bool UsesSpeculation => SpecType != SpeculativeType.None;

    public IReadOnlyList<string> CacheTypes => GgmlTypes.CacheTypes;

    public IReadOnlyList<string> FlashAttentionModes { get; } = ["on", "off", "auto"];

    public IReadOnlyList<string> SplitModes { get; } = ["layer", "row", "tensor", "none"];

    public IReadOnlyList<string> LoadModes { get; } = ["auto", "none", "mmap", "mlock", "mmap+mlock", "dio"];

    public IReadOnlyList<string> SpecTypes => SpeculativeType.All;

    public IReadOnlyList<string> ReasoningModes { get; } = ["on", "off", "auto"];

    public IReadOnlyList<string> ReasoningEfforts { get; } =
        ["default", "minimal", "low", "medium", "high", "xhigh", "max"];

    /// <summary>A setting was changed, by the user or from code; not raised while a profile is loaded.</summary>
    public event EventHandler? Changed;

    /// <summary>Shows the profile of a model, with the files that can go with it.</summary>
    public void Load(LaunchProfile p, ModelEntry model, IReadOnlyList<ModelEntry> all)
    {
        _loading = true;
        try
        {
            IsMoe = model.IsMoe;
            LayerMaximum = model.BlockCount + 1;
            MmprojChoices = Choices(ModelCatalog.Companions(model, all, ModelKind.Mmproj), p.MmprojPath);
            // Any smaller complete model can be a draft model too.
            DraftChoices = Choices(ModelCatalog.Companions(model, all, ModelKind.DraftHead)
                .Concat(all.Where(m => m.Kind == ModelKind.Model && m.SizeBytes < model.SizeBytes / 2)), p.DraftModelPath);

            ApplyLimits(p.Parallel, model);
            Engine = Core.Launch.Engine.All.Contains(p.Engine) ? p.Engine : Core.Launch.Engine.LlamaCpp;
            ContextSize = p.ContextSize;
            CacheTypeK = p.CacheTypeK;
            CacheTypeV = p.CacheTypeV;
            FlashAttention = p.FlashAttention;
            KvOffload = p.KvOffload;
            BatchSize = p.BatchSize;
            UBatchSize = p.UBatchSize;
            Parallel = p.Parallel;
            KvUnified = p.KvUnified;
            SplitMode = p.SplitMode;
            AutomaticSplit = p.TensorSplit.Count == 0;
            AllGpuLayers = p.GpuLayers is null;
            GpuLayers = p.GpuLayers ?? LayerMaximum;
            CpuMoeLayers = p.CpuMoeLayers;
            LoadMode = p.LoadMode;
            Threads = p.Threads;
            Mmproj = Find(MmprojChoices, p.MmprojPath);
            MmprojOffload = p.MmprojOffload;
            SpecType = p.SpecType;
            Draft = Find(DraftChoices, p.DraftModelPath);
            SpecNMax = p.SpecNMax;
            DraftCacheTypeK = p.DraftCacheTypeK;
            DraftCacheTypeV = p.DraftCacheTypeV;
            Temperature = p.Temperature;
            TopK = p.TopK;
            TopP = p.TopP;
            RepeatPenalty = p.RepeatPenalty;
            PresencePenalty = p.PresencePenalty;
            Reasoning = p.Reasoning;
            ReasoningEffort = p.ReasoningEffort;
            ReasoningPreserve = p.ReasoningPreserve;
            Host = p.Host;
            Port = p.Port;
            Alias = p.Alias;
            ApiKey = p.ApiKey;
            Metrics = p.Metrics;
            CacheReuse = p.CacheReuse;
            CacheRamMiB = p.CacheRamMiB;
            CheckpointMinStep = p.CheckpointMinStep;
            ExtraArguments = p.ExtraArguments;
            RadianceYaml = p.RadianceYaml;
        }
        finally
        {
            _loading = false;
        }
    }

    public void ApplyLimits(int parallel, ModelEntry model) =>
        ContextMaximum = Math.Max(512, (model.ContextLength > 0 ? model.ContextLength : 131072) * Math.Max(1, parallel));

    /// <param name="split">Proportions entered by the user, for a manual split.</param>
    public LaunchProfile ToProfile(string modelPath, IReadOnlyList<string> devices, IReadOnlyList<double> split) => new()
    {
        ModelPath = modelPath,
        Engine = Engine,
        Devices = devices,
        TensorSplit = AutomaticSplit || devices.Count < 2 ? [] : split,
        ContextSize = ContextSize,
        CacheTypeK = CacheTypeK,
        CacheTypeV = CacheTypeV,
        FlashAttention = FlashAttention,
        KvOffload = KvOffload,
        BatchSize = BatchSize,
        UBatchSize = UBatchSize,
        Parallel = Parallel,
        KvUnified = KvUnified,
        SplitMode = SplitMode,
        GpuLayers = AllGpuLayers ? null : GpuLayers,
        CpuMoeLayers = IsMoe ? CpuMoeLayers : 0,
        LoadMode = LoadMode,
        Threads = Threads,
        MmprojPath = Mmproj?.Path,
        MmprojOffload = MmprojOffload,
        SpecType = SpecType,
        DraftModelPath = UsesSpeculation ? Draft?.Path : null,
        SpecNMax = SpecNMax,
        DraftCacheTypeK = DraftCacheTypeK,
        DraftCacheTypeV = DraftCacheTypeV,
        Temperature = Temperature,
        TopK = TopK,
        TopP = TopP,
        RepeatPenalty = RepeatPenalty,
        PresencePenalty = PresencePenalty,
        Reasoning = Reasoning,
        ReasoningEffort = ReasoningEffort,
        ReasoningPreserve = ReasoningPreserve,
        Host = Host,
        Port = Port,
        Alias = Alias,
        ApiKey = ApiKey,
        Metrics = Metrics,
        CacheReuse = CacheReuse,
        CacheRamMiB = CacheRamMiB,
        CheckpointMinStep = CheckpointMinStep,
        ExtraArguments = ExtraArguments,
        RadianceYaml = RadianceYaml,
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is not (nameof(ContextMaximum) or nameof(LayerMaximum) or nameof(IsMoe)
                or nameof(MmprojChoices) or nameof(DraftChoices) or nameof(UsesSpeculation) or nameof(IsRadiance)
                or nameof(IsLlamaCpp)))
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static List<FileChoice> Choices(IEnumerable<ModelEntry> entries, string? selected)
    {
        var choices = entries.Select(e => new FileChoice(e.Name, e.Path)).Prepend(FileChoice.None).ToList();
        if (selected is not null && choices.All(c => c.Path != selected))
            choices.Add(new FileChoice(Path.GetFileNameWithoutExtension(selected), selected));
        return choices;
    }

    private static FileChoice Find(IReadOnlyList<FileChoice> choices, string? path) =>
        choices.FirstOrDefault(c => c.Path == path) ?? FileChoice.None;
}
