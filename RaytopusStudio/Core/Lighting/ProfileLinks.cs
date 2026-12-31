namespace RaytopusStudio.Core.Lighting;

// yalnızca açılış ve kapanış anında geçer, kullanıcının o arada seçtiği profil korunur
public sealed class ProfileLinks
{
    string? _linked, _back;

    // null: değişiklik yok
    public string? Check(string active, IReadOnlyList<LightingProfile> profiles, IReadOnlySet<string> running)
    {
        string? hit = profiles.FirstOrDefault(p => p.LinkedApps.Any(running.Contains))?.Name, before = _linked;
        if (hit == before) return null;
        _linked = hit;
        bool ours = before != null && active == before; // etkin profili kullanıcı değil biz seçmişiz
        if (hit != null)
        {
            if (!ours) _back = active; // bağlı programdan ötekine geçerken asıl profil unutulmasın
            return hit != active ? hit : null;
        }
        string? back = _back;
        _back = null;
        return ours && back != null && back != active && profiles.Any(p => p.Name == back) ? back : null;
    }

    public void Renamed(string from, string to)
    {
        if (_linked == from) _linked = to;
        if (_back == from) _back = to;
    }

    // bağlı program açıkken kapanırsa ayarlara bu yazılır
    public string Own(string active) => active == _linked && _back != null ? _back : active;
}