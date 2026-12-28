using TaleWorlds.Library;

namespace Missions.Agents.Packets
{
    public partial struct AgentData
    {
        internal const int SnapshotBytes = MovementSnapshotColumns.MotionBytes;

        internal MotionSnapshot Motion => new MotionSnapshot(
            position: Position,
            input: InputVector,
            look: LookDirection,
            movement: MovementDirection,
            speed: Speed,
            movementFlag: MovementFlag);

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
