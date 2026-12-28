using TaleWorlds.Library;

namespace Missions.Agents.Packets
{
    public partial struct AgentData
    {
        internal const int SnapshotBytes = MovementSnapshotColumns.MotionBytes;

        private (Vec3 Position, Vec2 Input, Vec3 Look, Vec2 Movement, float Speed, uint MovementFlag) Motion =>
            (Position, InputVector, LookDirection, MovementDirection, Speed, MovementFlag);

        internal bool FitsSnapshot() => MovementSnapshotColumns.FitsMotion(Motion);

        internal void WriteSnapshot(ref MovementSnapshotColumns columns)
        {
            columns.WriteMotion(Motion);
        }

        internal static AgentData ReadSnapshot(
            ref MovementSnapshotColumns columns,
            (int ShipIndex, Vec3 Local) deck,
            AgentMountData mount)
        {
            var motion = columns.ReadMotion();
            return new AgentData
            {
                Position = motion.Position,
                InputVector = motion.Input,
                LookDirection = motion.Look,
                MovementDirection = motion.Movement,
                Speed = motion.Speed,
                MovementFlag = motion.MovementFlag,
                DeckShipIndex = deck.ShipIndex,
                DeckLocal = deck.Local,
                MountData = mount,
            };
        }

        internal const int DeckSnapshotBytes =
            sizeof(int) +                       // DeckShipIndex
            MovementSnapshotColumns.Vec3Bytes;  // DeckLocal

        internal void WriteDeckSnapshot(ref MovementSnapshotColumns columns)
        {
            columns.WriteInt32(DeckShipIndex);
            columns.WriteVec3(DeckLocal);
        }

        internal static (int ShipIndex, Vec3 Local) ReadDeckSnapshot(ref MovementSnapshotColumns columns)
        {
            int shipIndex = columns.ReadInt32();
            Vec3 local = columns.ReadVec3();
            return (shipIndex, local);
        }
    }
}
