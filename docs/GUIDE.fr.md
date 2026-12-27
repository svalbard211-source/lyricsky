# LyricSky : guide complet

## Installation en 3 étapes

1. Sur la [page des versions](https://github.com/svalbard211-source/lyricsky/releases/latest), sous **Assets**, téléchargez **`LyricSky-Setup-x.y.z.exe`** (le fichier « Setup »).
2. Ouvrez-le et cliquez sur **Installer**. Pas besoin de droits administrateur. S'il manque à votre PC le runtime Microsoft Visual C++ ou WebView2, l'installeur les ajoute (Windows peut demander l'autorisation pour le runtime C++). Cochez **Lancer LyricSky au démarrage de Windows** si vous le voulez toujours là ; c'est décoché tant que vous ne le cochez pas. L'installeur télécharge aussi les modèles de voix, environ 830 Mo (67 Mo sur un PC sans AVX2, voir [Modèles de voix](#modèles-de-voix)) ; sans Internet, l'installation se termine quand même et LyricSky les récupère plus tard tout seul.
3. Lancez un morceau dans votre appli de musique. Les paroles s'affichent.

LyricSky n'est pas encore signé avec un certificat payant : la première fois, Windows SmartScreen peut afficher « Windows a protégé votre ordinateur ». Cliquez sur **Informations complémentaires**, puis **Exécuter quand même**. Pour vérifier que le fichier est bien celui publié, tapez `certutil -hashfile LyricSky-Setup-x.y.z.exe SHA256` dans une invite de commandes et comparez le résultat avec la ligne de `SHA256SUMS.txt`, sur la page de la version.

Configuration : Windows 10 (version 1809 ou plus récente) ou Windows 11, 64 bits.

Chaque version propose aussi un zip portable : décompressez-le où vous voulez et lancez `LyricSky.exe`. Il lui faut le [runtime Visual C++](https://aka.ms/vs/17/release/vc_redist.x64.exe) et, sur certains PC sous Windows 10, le [runtime WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) (sans lui, le plein écran passe à un affichage plus simple). La version portable télécharge seule les modèles de voix en arrière-plan au premier lancement.

## Quitter, lancer avec Windows, désinstaller

- **Quitter :** survolez la fenêtre et cliquez sur la **×** en haut à droite (en plein écran aussi), ou faites un clic droit sur LyricSky dans la barre des tâches puis **Fermer la fenêtre**. Il n'y a pas d'icône près de l'horloge.
- **Le rouvrir :** depuis le menu Démarrer. L'ouvrir alors qu'il tourne déjà ramène la fenêtre existante.
- **Lancer avec Windows :** se choisit dans l'installeur, décoché par défaut. Activé, LyricSky démarre rangé dans la barre des tâches et n'apparaît qu'avec les premières paroles. Pour l'arrêter : **Paramètres > Applications > Démarrage** (ou Gestionnaire des tâches > **Applications de démarrage**), et désactivez LyricSky.
- **Désinstaller :** **Paramètres > Applications > Applications installées > LyricSky > Désinstaller**. Cela efface aussi `%LOCALAPPDATA%\LyricSky` (réglages, paroles gardées, modèles téléchargés).

## Ce qu'il fait

- **Petite fenêtre toujours au premier plan.** Pochette, titre, artiste et paroles du moment, chaque mot s'allumant quand il est chanté. Au survol : précédent / lecture-pause / suivant, barre de progression, plein écran et quelques interrupteurs. On la déplace où on veut, on l'agrandit par le coin.
- **Discrète.** Quand un morceau n'a pas de paroles, elle le dit, puis se range dans la barre des tâches et revient seule au morceau suivant qui en a.
- **Karaoké plein écran.** Deux grandes lignes en 3D, la ligne chantée qui se remplit de couleur en continu, trois points qui donnent le départ après un silence. Derrière, un décor 3D qui bouge avec la musique : aurores boréales, tunnel de néon, galaxie, océan de lumière, hyperespace, ville, et un monde de blocs avec 13 biomes. Un vrai dragon animé passe de temps en temps. La roue crantée choisit le décor, les couleurs, l'énergie et la présence du dragon. Tant que le plein écran est ouvert, LyricSky passe un peu devant les autres programmes pour le processeur, pour que l'animation reste fluide.
- **Paroles calées sur la voix.** Les paroles trouvées en ligne sont souvent un peu en avance ou en retard. LyricSky écoute ce que joue votre PC, repère quand ça chante et décale les paroles pour tomber juste. Le réglage est gardé pour chaque morceau. Le bouton haut-parleur coupe cette écoute.
- **Paroles des morceaux qui n'en ont pas en ligne.** Avec ses modèles de voix, LyricSky écrit les paroles d'un morceau en l'écoutant, et cale les autres mot par mot. Écrire des paroles demande beaucoup au processeur : cela ne se fait qu'en plein écran ; une fois écrites, elles s'affichent aussi dans la petite fenêtre.
- **Discrète pendant les jeux.** La petite fenêtre ne fait qu'une vérification courte et légère du calage de chaque nouveau morceau. Quand un jeu tourne (ou qu'une appli occupe tout l'écran), LyricSky n'écoute plus rien et affiche seulement les paroles.
- **En plus.** Une petite fenêtre animée (le décor du plein écran, en petit) et des bords d'écran lumineux qui battent la mesure.
- **En français ou en anglais**, selon la langue de Windows.

## Confidentialité

Tout tourne sur votre PC. LyricSky n'a ni compte, ni statistiques, ni serveur à lui. Il contacte ces services, et seulement pour ça :

| Service | Quand | Ce qui est envoyé |
|---|---|---|
| [LRCLIB](https://lrclib.net) | à chaque nouveau titre qui joue et qui n'est pas encore dans le cache local | l'artiste et le titre de **tout ce qui joue** dans une appli ou un onglet visible dans le panneau multimédia, musique ou non (une vidéo, un podcast…) : jusqu'à 5 requêtes par nouveau titre |
| Recherche iTunes (Apple) | en plein écran seulement, quand la pochette donnée par le lecteur est petite | artiste et titre, pour trouver une pochette plus grande |
| GitHub | au plus une fois par jour | rien sur vous : il demande quelle est la dernière version de LyricSky et propose d'ouvrir la page de téléchargement s'il y en a une nouvelle |
| GitHub et Hugging Face | pendant l'installation, puis seulement s'il manque encore un modèle de voix | le téléchargement des modèles (rien sur vous) |

Pour caler les paroles sur la voix, LyricSky écoute la sortie son de votre PC (tout le son, pas seulement l'appli de musique). Ce son est analysé en mémoire puis oublié : il n'est jamais enregistré ni envoyé. Avec Whisper, en revanche, **les mots que Whisper entend** dans un morceau sans paroles en ligne sont écrits comme paroles et gardés dans le cache local ; si une vidéo ou un appel passe en même temps, ses mots peuvent s'y retrouver. Le bouton haut-parleur, en haut à droite de la fenêtre, coupe complètement l'écoute (les paroles suivent alors seulement l'horloge du lecteur). Une vidéo ou un appel en même temps peut aussi fausser le calage.

LyricSky garde ses réglages, les paroles déjà trouvées ou entendues (les 3 000 morceaux les plus récents), la liste des morceaux dont le calage est déjà vérifié et les modèles de voix dans `%LOCALAPPDATA%\LyricSky`. La désinstallation supprime ce dossier.

Aucun journal n'est écrit par défaut. Pour en obtenir un (pour signaler un bug), lancez `LyricSky.exe --log` ; le journal (il contient les titres écoutés) va dans `%LOCALAPPDATA%\LyricSky\logs`.

## Modèles de voix

En plus du petit modèle de voix qu'il contient, LyricSky se sert de trois modèles plus gros (environ 830 Mo en tout). Trop gros pour le fichier d'installation, ils sont téléchargés par l'installeur pendant l'installation, avec une barre de progression et sans aucune question :

- **Whisper** (OpenAI, small et large-v3-turbo) pour entendre les mots, caler les paroles mot par mot et écrire celles des morceaux qui n'en ont pas en ligne. Whisper demande un processeur avec **AVX2** (la plupart des PC de ces dix dernières années ; certains Pentium et Celeron ne l'ont pas) ; sans lui, Whisper n'est tout simplement pas téléchargé.
- **Kim Vocal 2** (Kimberley Jensen, du projet Ultimate Vocal Remover, 67 Mo), un détecteur de voix plus précis. Il n'a pas de licence publiée : LyricSky ne l'inclut donc jamais et le prend toujours dans la publication publique de ses auteurs.

S'il manque encore un modèle (version portable, pas d'Internet pendant l'installation), LyricSky le télécharge tout seul en arrière-plan, avec une petite ligne d'avancement dans la fenêtre qui ne gêne jamais, et réessaie plus tard en cas d'échec. En attendant, il marche avec son modèle inclus. Chaque fichier vient d'une version figée (jamais d'une branche qui bouge) et est vérifié par sa taille et une empreinte SHA-256 écrite dans le code de LyricSky avant usage. Les modèles tournent sur le processeur : sur un portable, le ventilateur peut se faire entendre pendant qu'un morceau est transcrit en plein écran. Ils ne sont chargés que lorsqu'un morceau en a besoin, puis retirés de la mémoire ; un morceau dont le calage est confirmé n'est plus réécouté.

## En cas de souci

- **La fenêtre dit « Lancez un morceau » alors que la musique joue.** Votre lecteur ne publie pas dans le panneau multimédia de Windows. La plupart le font ; certains sites et vieux lecteurs de bureau (par exemple le VLC classique pour Windows), non.
- **Plusieurs applis ou onglets jouent.** LyricSky suit celui qui s'est mis à jouer (ou a repris) en dernier.
- **Pas de barre de progression.** Certains sites ne donnent pas la durée du morceau à Windows. Les paroles avancent quand même depuis le début du morceau.
- **Paroles un peu décalées.** Laissez 20 à 30 secondes de chant : elles se recalent seules (sauf si l'écoute est coupée). Impossible en revanche si les paroles en ligne sont celles d'une autre version du morceau.

## Construire depuis les sources

Il faut Windows et le [SDK .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).

```
git clone https://github.com/svalbard211-source/lyricsky
cd lyricsky
dotnet publish src/LyricSky.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```

`publish\LyricSky.exe` se lance tel quel (gardez les fichiers qui l'accompagnent). `LyricSky.sln`, à la racine, ouvre le projet dans Visual Studio ou Rider. Les commentaires du code sont en français ; l'interface et le journal de diagnostic sont en anglais (et en français pour l'interface). Pour voir la page plein écran dans un navigateur sans l'appli, servez `src/web` en HTTP (par exemple `python -m http.server` depuis ce dossier) et ouvrez `http://localhost:8000/karaoke.html#demo`.

### Pour les mainteneurs

Si vous publiez votre propre copie, mettez votre compte dans la constante `Repo` de `src/AppInfo.cs` (envoyée à LRCLIB et utilisée pour la recherche de nouvelle version), ainsi que dans `src/LyricSky.csproj`, `installer/LyricSky.iss` et les deux README.

Pour publier une version, poussez une étiquette comme `v1.0.0`. Le workflow GitHub Actions `.github/workflows/release.yml` construit l'appli, l'installeur (Inno Setup) et un zip portable, et les attache à une nouvelle version avec leurs empreintes.

`tools/` contient les scripts qui ont converti le modèle de Spleeter en `src/vocals.onnx` ; inutiles pour construire l'appli.

## Crédits

- Dragon : « [Dragon Flying Test](https://sketchfab.com/3d-models/dragon-flying-test-bc982b8da22a4a2ba8097b1e424ae38b) » de [joshpurple](https://sketchfab.com/joshpurple), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), converti pour LyricSky.
- Textures des blocs : « [Pixel Perfection](https://github.com/minetest-texture-packs/pixel-perfection) » de XSSheep et ses contributeurs, [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), adaptées (les textures adaptées restent sous CC BY-SA 4.0).
- Détection de la voix : modèle 2stems de [Spleeter](https://github.com/deezer/spleeter), par Deezer Research (MIT), converti en ONNX.
- Modèles de voix, téléchargés depuis leurs sources d'origine : [Whisper](https://github.com/openai/whisper) d'OpenAI via [whisper.cpp](https://github.com/ggml-org/whisper.cpp) et [Whisper.net](https://github.com/sandrohanea/whisper.net) ; Kim Vocal 2 de Kimberley Jensen.
- Paroles : [LRCLIB](https://lrclib.net), base de paroles libre et ouverte. Les paroles appartiennent à leurs auteurs et éditeurs.
- Construit avec [ONNX Runtime](https://github.com/microsoft/onnxruntime), [NAudio](https://github.com/naudio/NAudio) et [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

Détails et textes des licences : [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

LyricSky n'est affilié à aucun service de musique. Les noms de produits appartiennent à leurs propriétaires.

## Licence

Le code est sous [licence MIT](../LICENSE). Les textures des blocs (`src/web/textures/`) sont sous CC BY-SA 4.0 et le modèle du dragon sous CC BY 4.0.
