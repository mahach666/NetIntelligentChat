using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>One value an external engine offers to choose from.</summary>
    public class EngineChoice
    {
        public string Id { get; set; }

        /// <summary>The engine's own name of the value; may be empty.</summary>
        public string Name { get; set; }

        public string Description { get; set; }
    }

    /// <summary>A model of an external engine.</summary>
    public sealed class EngineModel : EngineChoice
    {
        /// <summary>Reasoning efforts of this model; empty: it has none; null: the engine tells them only for the model in use (<see cref="EngineState.Efforts"/>).</summary>
        public IReadOnlyList<EngineChoice> Efforts { get; set; }
    }

    public enum EngineLimitLevel
    {
        Normal,
        Warning,
        Critical,
    }

    /// <summary>One usage limit of the account an external engine works with.</summary>
    public sealed class EngineLimit
    {
        public const double WarningPercent = 80;
        public const double CriticalPercent = 90;

        /// <summary>Tells the limits of one engine apart, not for the user.</summary>
        public string Id { get; set; }

        /// <summary>What the limit is for ("5 hours", "Week"), ready to be shown.</summary>
        public string Name { get; set; }

        /// <summary>How much is used, 0–100.</summary>
        public double UsedPercent { get; set; }

        /// <summary>When the limit starts anew (UTC); null: not known.</summary>
        public DateTime? ResetsAt { get; set; }

        public EngineLimitLevel Level { get; set; }

        /// <summary>The level by the percentage alone, for engines that do not tell it.</summary>
        public static EngineLimitLevel LevelOf(double usedPercent) =>
            usedPercent >= CriticalPercent ? EngineLimitLevel.Critical : usedPercent >= WarningPercent ? EngineLimitLevel.Warning : EngineLimitLevel.Normal;
    }

    /// <summary>What an external engine says about its models and limits. A snapshot: it is replaced, never changed.</summary>
    public sealed class EngineState
    {
        public static readonly EngineState Empty = new EngineState();

        public IReadOnlyList<EngineModel> Models { get; set; } = new EngineModel[0];

        /// <summary>The model of the list that stands for "the engine decides"; null: there is no such model in the list.</summary>
        public string DefaultModelId { get; set; }

        /// <summary>The choice in force: what the engine has accepted, or what its next start applies. Empty: the engine decides.</summary>
        public string ChosenModelId { get; set; } = "";

        /// <summary>The model in use; null: not known.</summary>
        public string ModelId { get; set; }

        /// <summary>Efforts of the model in use, for engines that do not tell them per model.</summary>
        public IReadOnlyList<EngineChoice> Efforts { get; set; } = new EngineChoice[0];

        /// <summary>The effort in use; null: not known or the engine decides.</summary>
        public string EffortId { get; set; }

        /// <summary>The engine can tell the limits of its account, even if it has not done so yet.</summary>
        public bool HasLimits { get; set; }

        /// <summary>Known limits; null: not read yet.</summary>
        public IReadOnlyList<EngineLimit> Limits { get; set; }

        /// <summary>When <see cref="Limits"/> were read (UTC).</summary>
        public DateTime? LimitsAt { get; set; }

        /// <summary>The version of the running program; null: not known.</summary>
        public string Version { get; set; }

        public EngineState Copy() => (EngineState)MemberwiseClone();

        /// <summary>The model with this identifier; an empty one means the engine's own choice. Null: not in the list.</summary>
        public EngineModel FindModel(string modelId)
        {
            var id = string.IsNullOrEmpty(modelId) ? DefaultModelId ?? ModelId : modelId;
            return Models.FirstOrDefault(m => m.Id == id);
        }

        /// <summary>The efforts to choose from with this model.</summary>
        public IReadOnlyList<EngineChoice> EffortsOf(string modelId) => FindModel(modelId)?.Efforts ?? Efforts;

        /// <summary>The effort if this model may have it; empty if the model is known not to have it.</summary>
        public string EffortFor(string modelId, string effortId) =>
            FindModel(modelId)?.Efforts?.All(e => e.Id != effortId) == true ? "" : effortId ?? "";
    }

    /// <summary>The state of one connection: every change replaces the snapshot and is announced.</summary>
    internal sealed class EngineStateHolder
    {
        private readonly object _gate = new object();
        private readonly Action _changed;
        private EngineState _state;

        public EngineStateHolder(EngineState initial, Action changed)
        {
            _state = initial ?? EngineState.Empty;
            _changed = changed;
        }

        public EngineState Current
        {
            get
            {
                lock (_gate)
                    return _state;
            }
        }

        public void Update(Action<EngineState> change)
        {
            lock (_gate)
            {
                var next = _state.Copy();
                change(next);
                _state = next;
            }
            _changed();
        }
    }

    /// <summary>
    /// An optional part of an agent connection: the model, the reasoning effort and the limits of an external engine, without losing the conversation.
    /// An empty identifier everywhere means "as the engine decides".
    /// </summary>
    public interface IEngineControls
    {
        EngineState State { get; }

        /// <summary><see cref="State"/> was replaced. Raised on any thread.</summary>
        event Action StateChanged;

        /// <summary>
        /// Starts the engine before there is a message for it. The user has only opened a list, so nothing may open on the screen:
        /// an engine that needs a sign-in in the browser throws an <see cref="AgentException"/> instead.
        /// </summary>
        Task PrepareAsync(CancellationToken cancellation);

        /// <summary>
        /// Switches the model and the effort for the next messages. While the engine is not running the choice is kept and used at its start.
        /// false: this engine takes them only when it is started anew. Throws <see cref="AgentException"/> when the engine refuses the choice;
        /// a part it has accepted before that stays in force, see <see cref="EngineState.ChosenModelId"/> and <see cref="EngineState.EffortId"/>.
        /// Not to be called during an answer.
        /// </summary>
        Task<bool> ChooseAsync(string modelId, string effortId, CancellationToken cancellation);

        /// <summary>Reads the limits again if the engine runs and tells them. A failure leaves the earlier ones.</summary>
        Task RefreshLimitsAsync(CancellationToken cancellation);
    }
}
