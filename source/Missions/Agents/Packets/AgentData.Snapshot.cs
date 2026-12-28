using TaleWorlds.Library;

namespace Missions.Agents.Packets
{
    public partial struct AgentData
    {
        internal const int SnapshotBytes = MovementSnapshotColumns.MotionBytes;

        internal bool FitsSnapshot() => MovementSnapshotColumns.FitsMotion(
            Position, InputVector, LookDirection, MovementDirection, Speed, MovementFlag);

        internal void WriteSnapshot(ref MovementSnapshotColumns columns)
        {
            columns.WritePosition(Position);
            columns.WriteDirection(InputVector);
            columns.WriteDirection(LookDirection);
            columns.WriteDirection(MovementDirection);
            columns.WriteSpeed(Speed);
            columns.WriteByte((byte)MovementFlag);
        }

        // Read each column in the order used by WriteSnapshot.
        internal static AgentData ReadSnapshot(
            ref MovementSnapshotColumns columns,
            (int ShipIndex, Vec3 Local) deck,
            AgentMountData mount) => new AgentData
        {
            Position = columns.ReadPosition(),
            InputVector = columns.ReadDirection2(),
            LookDirection = columns.ReadDirection3(),
            MovementDirection = columns.ReadDirection2(),
            Speed = columns.ReadSpeed(),
            MovementFlag = columns.ReadByte(),
            DeckShipIndex = deck.ShipIndex,
            DeckLocal = deck.Local,
            MountData = mount,
        };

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
