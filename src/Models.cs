using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
namespace LyricSky;

// Modèles de voix trop gros pour le paquet : l'installeur les télécharge, et l'appli va chercher seule, en arrière-plan,
// ceux qui manquent encore (version portable, pas d'Internet pendant l'installation). Rien n'est demandé à l'utilisateur.
// Chaque fichier a son adresse figée (une version précise, jamais une branche qui bouge), sa taille et son empreinte
// SHA-256 écrites ici : un fichier changé à la source, même par son auteur, est refusé.
// installer/LyricSky.iss reprend les mêmes adresses, tailles et empreintes (le workflow vérifie qu'elles concordent).
// En attendant, l'appli marche avec le modèle de voix inclus (vocals.onnx).
sealed record ModelFile(string Name, string Url, long Bytes, string Sha256);

static class Models
{
    public static string Dir => AppInfo.Sub("models");

    // Kim Vocal 2 (MDX-Net, Kimberley Jensen), depuis le dépôt public des modèles d'Ultimate Vocal Remover.
    // Pas de licence publiée : jamais inclus dans le dépôt ni dans le paquet, toujours pris à cette source.
    public static readonly ModelFile KimVocal2 = new("kim-vocal-2.onnx",
        "https://github.com/TRvlvr/model_repo/releases/download/all_public_uvr_models/Kim_Vocal_2.onnx", 66_759_214,
        "CE74EF3B6A6024CE44211A07BE9CF8BC6D87728CC852A68AB34EB8E58CDE9C8B");
    // Whisper (OpenAI) au format de whisper.cpp, dépôt ggerganov/whisper.cpp de Hugging Face figé sur le commit 5359861c.
    const string WhisperRev = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";
    public static readonly ModelFile WhisperSmall = new("whisper-small-q5_1.bin", WhisperRev + "ggml-small-q5_1.bin", 190_085_487,
        "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB");
    public static readonly ModelFile WhisperTurbo = new("whisper-large-v3-turbo-q5_0.bin", WhisperRev + "ggml-large-v3-turbo-q5_0.bin", 574_041_195,
        "394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2");

    // Whisper tel que livré par Whisper.net (whisper.cpp) demande un processeur avec AVX, AVX2 et FMA (la plupart des PC
    // depuis 2013-2015). Sans eux, il n'est pas téléchargé : seul Kim Vocal 2, qui n'en a pas besoin, l'est.
    public static readonly bool WhisperSupported = System.Runtime.Intrinsics.X86.Avx.IsSupported
        && System.Runtime.Intrinsics.X86.Avx2.IsSupported && System.Runtime.Intrinsics.X86.Fma.IsSupported;
    // dans l'ordre de téléchargement : le plus utile et le plus petit d'abord
    public static readonly ModelFile[] All = WhisperSupported ? new[] { KimVocal2, WhisperSmall, WhisperTurbo } : new[] { KimVocal2 };

    public static string PathOf(ModelFile m) => Path.Combine(Dir, m.Name);

    // un modèle est prêt quand son empreinte a été vérifiée au téléchargement (fichier .ok, écrit par l'appli ou par
    // l'installeur) et que sa taille n'a pas bougé
    public static bool IsReady(ModelFile m)
    {
        try
        {
            string p = PathOf(m), ok = p + ".ok";
            if (!File.Exists(p) || !File.Exists(ok)) return false;
            var parts = File.ReadAllText(ok).Trim().Split(' ');
            // l'empreinte notée doit être celle attendue aujourd'hui : un fichier d'une autre version est téléchargé à nouveau
            return parts.Length == 2 && parts[0].Equals(m.Sha256, StringComparison.OrdinalIgnoreCase)
                && long.TryParse(parts[1], out long len) && len == m.Bytes && new FileInfo(p).Length == len;
        }
        catch { return false; }
    }

    static readonly Regex Hex64 = new("^[0-9a-fA-F]{64}$");
    static readonly HttpClient Http = MakeClient();
    static HttpClient MakeClient()
    {
        // une heure au plus par essai : un gros fichier sur une connexion lente reprend là où il s'était arrêté
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return h;
    }

    // Télécharge un modèle et vérifie son empreinte ; got reçoit le nombre d'octets déjà là.
    // Un essai interrompu laisse son fichier .part : le suivant reprend à sa fin (requête Range) au lieu de tout refaire.
    // Un fichier faux (taille ou empreinte) est effacé et l'erreur remonte.
    public static async Task Download(ModelFile m, Action<long> got, CancellationToken ct)
    {
        if (!Hex64.IsMatch(m.Sha256)) throw new InvalidDataException($"{m.Name}: invalid checksum in the code");
        Directory.CreateDirectory(Dir);
        string path = PathOf(m), part = path + ".part";
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > m.Bytes) { File.Delete(part); have = 0; }
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16]; int n;
            if (have > 0)
            {
                // ce qui est déjà là entre dans l'empreinte, sans être téléchargé à nouveau
                await using var old = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
                long left = have;
                while (left > 0 && (n = await old.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), ct).ConfigureAwait(false)) > 0)
                { sha.AppendData(buf, 0, n); left -= n; }
                if (left != 0) throw new IOException($"{m.Name}: partial file changed while reading");
                got(have);
            }
            if (have < m.Bytes)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, m.Url);
                if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                if (have > 0 && (resp.StatusCode != HttpStatusCode.PartialContent || resp.Content.Headers.ContentRange?.From != have))
                {
                    // le serveur renvoie tout le fichier : on repart de zéro
                    if (resp.StatusCode == HttpStatusCode.PartialContent) throw new InvalidDataException($"{m.Name}: unexpected range");
                    have = 0; sha.GetHashAndReset();
                }
                if (resp.Content.Headers.ContentLength is long len && have + len != m.Bytes)
                    throw new InvalidDataException($"{m.Name}: unexpected size {have + len} (expected {m.Bytes})");
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                var last = DateTime.MinValue;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    have += n;
                    if (have > m.Bytes) throw new InvalidDataException($"{m.Name}: larger than expected");
                    sha.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(500)) { last = DateTime.UtcNow; got(have); }
                }
            }
            if (have != m.Bytes) throw new IOException($"{m.Name}: download cut short ({have} of {m.Bytes} bytes)");
            string actual = Convert.ToHexString(sha.GetHashAndReset());
            if (!actual.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{m.Name}: checksum mismatch");
            File.Move(part, path, true);
            File.WriteAllText(path + ".ok", $"{actual} {m.Bytes}");
            got(m.Bytes);
        }
        catch (InvalidDataException) { try { File.Delete(part); } catch { } throw; }   // fichier faux : rien à reprendre
    }
}
