using Colossal.Serialization.Entities;
using Unity.Entities;

namespace LandValueCustomize.Components
{
    public enum LandValueMode : byte
    {
        /// <summary>
        /// Add/subtract a Gaussian-faded delta on top of vanilla simulated land value.
        /// </summary>
        Offset = 0,

        /// <summary>
        /// Smoothly blend land value toward a specified target value inside the polygon,
        /// fading back to vanilla land value outside via a Gaussian curve.
        /// </summary>
        Target = 1
    }

    public enum BuildingLevelStrategy : byte
    {
        /// <summary>
        /// Gently boosts BuildingCondition alongside net-excess rent buffering so raised land value
        /// smoothly drives spawnable buildings to level up instead of abandoning.
        /// </summary>
        CoupledLevelUp = 0,

        /// <summary>
        /// Buffers excess rent caused by artificially raised land value while letting
        /// buildings level up strictly at vanilla economic pace.
        /// </summary>
        RentBufferOnly = 1,

        /// <summary>
        /// Prevents spawnable buildings at or above LockLevelCap from leveling up while
        /// protecting them from high-rent decay/abandonment.
        /// </summary>
        LockAppearance = 2,

        /// <summary>
        /// Pure vanilla building leveling and rent behavior.
        /// </summary>
        Vanilla = 3
    }

    /// <summary>
    /// Singleton header persisted inside the savegame so cell-map smoothing and actual applied
    /// deltas survive save/reload without baseline drift.
    /// </summary>
    public struct LandValueModStateHeader : IComponentData, ISerializable
    {
        private const int kCurrentVersion = 1;

        public int m_CellCount;
        public byte m_SavedValueMode;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(kCurrentVersion);
            writer.Write(m_CellCount);
            writer.Write(m_SavedValueMode);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int version);
            if (version >= 1)
            {
                reader.Read(out m_CellCount);
                reader.Read(out m_SavedValueMode);
            }
        }
    }

    /// <summary>
    /// Sparse persisted cell entry on the singleton entity storing only non-zero cell deltas.
    /// </summary>
    public struct LandValueCellStateEntry : IBufferElementData, ISerializable
    {
        public int m_CellIndex;
        public float m_SmoothedRequestedDelta;
        public float m_ActualAppliedDelta;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(m_CellIndex);
            writer.Write(m_SmoothedRequestedDelta);
            writer.Write(m_ActualAppliedDelta);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out m_CellIndex);
            reader.Read(out m_SmoothedRequestedDelta);
            reader.Read(out m_ActualAppliedDelta);
        }
    }

    /// <summary>
    /// Attached to modified road edges so each edge tracks its own vanilla baseline
    /// independently from the 128x128 LandValueCell grid and survives save/reload.
    /// </summary>
    public struct RoadLandValueState : IComponentData, ISerializable
    {
        private const int kCurrentVersion = 1;

        public float m_SmoothedRequestedDelta;
        public float m_ActualAppliedDelta;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(kCurrentVersion);
            writer.Write(m_SmoothedRequestedDelta);
            writer.Write(m_ActualAppliedDelta);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int version);
            if (version >= 1)
            {
                reader.Read(out m_SmoothedRequestedDelta);
                reader.Read(out m_ActualAppliedDelta);
            }
        }
    }

    /// <summary>
    /// Attached to residential households whose rent was buffered so we track:
    /// - Remappable Entity m_Property (survives save/load index remapping &amp; version reuse)
    /// - m_LastAdjustFrame (aligns with RentAdjustSystem's 16-group UpdateFrame cycle)
    /// - m_LastPolicyRent / m_LastBaselineRent / m_LastBufferedRent / m_LastDiscount
    /// - m_NeedsReconcile (flags legacy v1/v2 records for safe reconciliation without double-discounting)
    /// </summary>
    public struct RentBufferState : IComponentData, ISerializable
    {
        private const int kCurrentVersion = 3;

        public Entity m_Property;
        public uint m_LastAdjustFrame;
        public int m_LastPolicyRent;
        public int m_LastBaselineRent;
        public int m_LastBufferedRent;
        public int m_LastDiscount;
        public byte m_NeedsReconcile;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(kCurrentVersion);
            writer.Write(m_Property);
            writer.Write(m_LastAdjustFrame);
            writer.Write(m_LastPolicyRent);
            writer.Write(m_LastBaselineRent);
            writer.Write(m_LastBufferedRent);
            writer.Write(m_LastDiscount);
            writer.Write(m_NeedsReconcile);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int version);
            if (version >= 3)
            {
                reader.Read(out m_Property);
                reader.Read(out m_LastAdjustFrame);
                reader.Read(out m_LastPolicyRent);
                reader.Read(out m_LastBaselineRent);
                reader.Read(out m_LastBufferedRent);
                reader.Read(out m_LastDiscount);
                reader.Read(out m_NeedsReconcile);
            }
            else if (version == 2)
            {
                m_Property = Entity.Null;
                m_LastAdjustFrame = 0;
                m_LastPolicyRent = 0;
                reader.Read(out int _); // legacy raw m_PropertyIndex (cannot be trusted after remap)
                reader.Read(out m_LastBaselineRent);
                reader.Read(out m_LastBufferedRent);
                reader.Read(out m_LastDiscount);
                m_NeedsReconcile = 1;
            }
            else if (version == 1)
            {
                m_Property = Entity.Null;
                m_LastAdjustFrame = 0;
                m_LastPolicyRent = 0;
                m_LastBaselineRent = 0;
                reader.Read(out m_LastBufferedRent);
                reader.Read(out m_LastDiscount);
                m_NeedsReconcile = 1;
            }
        }
    }

    /// <summary>
    /// Kept for backward compatibility when loading saves created with v1/v2.
    /// Automatically migrated to native District Policy on load.
    /// </summary>
    public struct LandValueDistrictData : IComponentData, ISerializable
    {
        private const int kCurrentVersion = 2;

        public bool m_Enabled;
        public float m_LandValue;
        public float m_LivabilityBonus;
        public float m_SigmaMeters;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(kCurrentVersion);
            writer.Write(m_Enabled);
            writer.Write(m_LandValue);
            writer.Write(m_LivabilityBonus);
            writer.Write(m_SigmaMeters);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int version);
            if (version >= 2)
            {
                reader.Read(out m_Enabled);
                reader.Read(out m_LandValue);
                reader.Read(out m_LivabilityBonus);
                reader.Read(out m_SigmaMeters);
            }
            else if (version == 1)
            {
                reader.Read(out m_Enabled);
                reader.Read(out byte _);
                reader.Read(out m_LandValue);
                reader.Read(out m_LivabilityBonus);
                reader.Read(out m_SigmaMeters);
                reader.Read(out float _);
            }
        }
    }
}
