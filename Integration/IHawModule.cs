namespace HawCore;

// Module registrar contract. HawCore discovers non-abstract implementers with a public
// parameterless constructor in its own assembly, ordered by full type name, and calls Register once.
public interface IHawModule
{
    void Register();
}
