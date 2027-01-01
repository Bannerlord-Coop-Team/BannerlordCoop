using TaleWorlds.Library;

namespace Missions.Agents.Packets
{
    public partial struct AgentData
    {
        internal const int SnapshotBytes = MotionSnapshot.Bytes;

        // Not a [ProtoMember], so protobuf ignores it.
        internal MotionSnapshot Motion
        {
            get => new MotionSnapshot(
                position: Position,
                input: InputVector,
                look: LookDirection,
                movement: MovementDirection,
                speed: Speed,
                movementFlag: MovementFlag);
            private set
            {
                Position = value.Position;
                InputVector = value.Input;
                LookDirection = value.Look;
                MovementDirection = value.Movement;
                Speed = value.Speed;
                MovementFlag = value.MovementFlag;
            }
        }

        internal bool FitsSnapshot() => Motion.Fits();

        internal void WriteSnapshot(ref MovementSnapshotColumns columns) => Motion.Write(ref columns);

        internal static AgentData ReadSnapshot(
            ref MovementSnapshotColumns columns,
            (int ShipIndex, Vec3 Local) deck,
            AgentMountData mount) => new AgentData
        {
            Motion = MotionSnapshot.Read(ref columns),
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
