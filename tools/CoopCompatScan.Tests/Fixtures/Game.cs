namespace CoopCompatScan.Tests.Fixtures;

/// <summary>Stands in for a game base class, so lookups have a base type to go through.</summary>
internal class GameBase
{
    public int Gold { get; set; }

    private int Stash { get; set; }

    public virtual void Tick() { }

    public void Inherited() { }

    public void Overloaded(int amount) { }

    private void Hidden() { }

    private void Save() { }
}

/// <summary>Gives Game a property it implements explicitly.</summary>
internal interface IScore
{
    int Score { get; }
}

/// <summary>Stands in for the game class the patch fixtures target.</summary>
internal class Game : GameBase, IScore
{
    public Game() { }

    public Game(int seed) { }

    static Game() { }

    public int Speed { get; set; }

    public override void Tick() { }

    public void Update() { }

    public void Reset() { }

    public void Overloaded() { }

    public void save() { }

    int IScore.Score => 0;
}
