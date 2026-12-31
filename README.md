# aniworlddl-Jellyfin-bridge

[Deutsch](#deutsch) | [English](#english)

## Deutsch

Ein Jellyfin-Plugin, das Anfragen aus [Seerr](https://github.com/seerr-team/seerr) an den [AniWorld-Downloader](https://github.com/phoenixthrush/AniWorld-Downloader) weitergibt. Wer eine Serie anfragt, sieht den Fortschritt in Jellyfin. Sobald die erste Folge fertig ist, steht die Serie in der Bibliothek.

### Funktionen

- Gibt neue Anfragen automatisch an den Downloader weiter. Gesucht wird zuerst auf AniWorld, danach auf SerienStream. Anime werden nie über SerienStream geladen.
- Überspringt Folgen, die schon in Jellyfin oder in der Warteschlange sind.
- Prüft offene Anfragen täglich und lädt neue Folgen nach.
- Zeigt in Jellyfin einen Balken mit dem Stand des Downloads.
- Öffnet Captchas in einem Fenster in Jellyfin, am PC und am Handy.
- Hält Anfragen mit mehr als 50 Folgen an, bis du sie genehmigst. Die Grenze lässt sich ändern.
- Liest neue Folgen gleich in Jellyfin ein und holt die Metadaten.

Filme werden nicht unterstützt.

### Voraussetzungen

- Jellyfin 12.4 oder neuer
- Seerr, mit Jellyfin verbunden. Sonarr brauchst du nicht.
- AniWorld-Downloader mit Weboberfläche

Getestet mit Jellyfin 12.4, Seerr 3.5.2 und AniWorld-Downloader 5.8.5.

### Benutzte Plugins

Diese Plugins laufen auf meinem Server neben der Bridge. Nötig ist keines davon. Ohne Jellyfin Enhanced fragst du auf der Seite von Seerr an statt in Jellyfin.

| Plugin | Version | Wofür |
|---|---|---|
| [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced) | 12.20.0.0 | Zeigt Treffer aus Seerr in der Jellyfin-Suche, dort kannst du Serien gleich anfragen |
| [Streamyfin](https://github.com/streamyfin/jellyfin-plugin-streamyfin) | 0.71.0.0 | Gehört zur App Streamyfin und meldet neue Folgen aufs Handy |
| [Intro Skipper](https://github.com/intro-skipper/intro-skipper) | 12.0.8.0 | Erkennt den Vorspann und überspringt ihn |
| [AniDB](https://github.com/jellyfin/jellyfin-plugin-anidb) | 13.0.0.0 | Metadaten für Anime |
| [TheTVDB](https://github.com/jellyfin/jellyfin-plugin-tvdb) | 24.0.0.0 | Metadaten für Serien |
| [Mind the Gaps](https://github.com/IDisposable/jellyfin-plugin-mindthegaps) | 12.0.11.0 | Zeigt, welche Filme und Folgen in der Bibliothek fehlen |
| [Reports](https://github.com/jellyfin/jellyfin-plugin-reports) | 20.0.0.0 | Berichte über die Bibliothek |
| [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) | 3.0.3.0 | Lässt andere Plugins die Weboberfläche anpassen |

### Installation

1. Lade das ZIP unter [Releases](https://github.com/LostCube/aniworlddl-Jellyfin-bridge/releases) herunter.
2. Lege im Plugin-Ordner von Jellyfin einen Ordner `aniworlddl-Jellyfin-bridge` an und entpacke das ZIP dort hinein.
3. Starte Jellyfin neu.

| Jellyfin läuft als | Plugin-Ordner |
|---|---|
| Docker, Unraid | `plugins` in dem Ordner, der im Container unter `/config` eingebunden ist |
| Linux-Paket | `/var/lib/jellyfin/plugins` |
| Windows | `C:\ProgramData\Jellyfin\Server\plugins` |

Danach sieht es dort so aus:

```
plugins/
└── aniworlddl-Jellyfin-bridge/
    ├── Jellyfin.Plugin.AniworldBridge.dll
    └── meta.json
```

Für ein Update ersetzt du die beiden Dateien und startest Jellyfin neu.

#### Über den Plugin-Katalog

Das geht nur, solange dieses Repository öffentlich ist. Klick in der Jellyfin-Verwaltung unter „Plugins“ auf „Repositories verwalten“ und trag diese Adresse ein:

```
https://raw.githubusercontent.com/LostCube/aniworlddl-Jellyfin-bridge/main/manifest.json
```

Danach steht das Plugin in der Liste der verfügbaren Plugins. Starte Jellyfin nach der Installation neu.

### Einrichten

#### 1. Ordner im Downloader

Der Downloader muss in die Ordner schreiben, aus denen Jellyfin liest. In Docker bindest du sie ein, zum Beispiel so:

```yaml
    volumes:
      - /pfad/zu/medien/Anime:/app/Anime
      - /pfad/zu/medien/Serien:/app/Serien
```

Lege danach in den Einstellungen des Downloaders unter „Eigene Pfade“ für jeden Ordner einen Pfad an. Der Ordner muss dort genauso heißen wie in Jellyfin, also `Anime` zu `Anime`. Einen Pfad wählst du als Standard für AniWorld, einen für SerienStream.

Neue Folgen einer vorhandenen Serie landen in deren Ordner. Fehlt dafür der Pfad im Downloader, lädt das Plugin nichts und nennt im Verlauf den Grund.

#### 2. API-Schlüssel

- Downloader: Lege ihn in den Einstellungen unter „API-Schlüssel“ mit „Lesen und herunterladen“ an. Er wird nur einmal angezeigt.
- Seerr: Er steht in den Einstellungen unter „Allgemein“.

#### 3. Plugin

Öffne in der Jellyfin-Verwaltung „aniworlddl-Jellyfin-bridge“, trag beide Adressen und Schlüssel ein und klick auf „Verbindung testen“. Das speichert auch. Läuft Jellyfin in Docker, nimm die IP-Adresse des Servers und nicht `localhost`.

Anfragen, die zu diesem Zeitpunkt schon offen sind, überspringt das Plugin. Mit „Erneut“ im Verlauf holst du sie nach.

### Captchas

Fragt die Seite nach einem Captcha, bekommt der Anfragende in Jellyfin einen Hinweis. Admins sehen ihn auch, auf Wunsch alle Nutzer. Pro Folge hast du zwei Minuten Zeit. Antwortet zwei Folgen lang niemand, hält das Plugin den Auftrag an, damit andere Downloads nicht warten. Mit „Captcha lösen“ geht es weiter, sonst versucht es das Plugin am nächsten Tag noch einmal.

Hinweis und Balken erscheinen überall, wo Jellyfin seine Weboberfläche zeigt, also im Browser und in den offiziellen Handy-Apps (getestet unter Android). Apps mit eigener Oberfläche, etwa auf dem Fernseher, zeigen sie nicht.

Setze in der `.env` des Downloaders `ANIWORLD_UBLOCK=1`, sonst öffnet das erste Antippen oft nur Werbung. Hast du den Downloader mit pip installiert, führe vorher einmal `aniworld --setup-ublock` aus.

### Wenn etwas nicht klappt

#### Serie nicht gefunden oder falsch zugeordnet

Klick im Verlauf auf „Link“ und trag die Adresse der Serie ein. Ein Link mit `/staffel-5` am Ende lädt genau diese Staffel.

#### Staffeln sind anders eingeteilt

Seerr zählt nach TMDB oder TheTVDB, die Seiten oft anders. Das Plugin rechnet um, wenn die Folgenzahlen zusammenpassen. Sonst bittet es um einen Link zur Staffel.

#### Serie liegt doppelt in der Bibliothek

Der Downloader benennt neue Ordner nach `ANIWORLD_NAMING_TEMPLATE` in seiner `.env`, voreingestellt ist `Titel (Jahr) [imdbid-...]`. Heißt dein vorhandener Ordner anders, entsteht daneben ein zweiter. Pass die Vorlage an oder benenne deinen Ordner um.

#### Gelöschte Anfrage lässt sich nicht neu stellen

Das liegt am Zwischenspeicher von Jellyfin Enhanced. Schalte dort „Disable server-side response cache“ ein.

#### Etwas anderes

Der Verlauf im Plugin nennt bei jeder Anfrage den Grund. Mehr steht im Jellyfin-Log unter `AniworldBridge`.

### Selbst bauen

Mit Docker:

```bash
./build.sh
```

Oder mit dem .NET-SDK 10:

```bash
dotnet test tests
dotnet publish src -c Release
```

Das ZIP liegt danach in `dist/`.

Für eine neue Version erhöhst du die Nummer in `src/Jellyfin.Plugin.AniworldBridge.csproj`, pushst und setzt den passenden Tag, zum Beispiel `v1.0.1.0`. GitHub baut das Release dann selbst.

## English

A Jellyfin plugin that passes requests from [Seerr](https://github.com/seerr-team/seerr) to [AniWorld-Downloader](https://github.com/phoenixthrush/AniWorld-Downloader). Whoever requests a series sees the progress in Jellyfin. As soon as the first episode is done, the series is in the library.

The plugin itself is in German only. This guide gives its button names in German, with a translation.

### Features

- Passes new requests to the downloader automatically. It searches AniWorld first, then SerienStream. Anime is never downloaded from SerienStream.
- Skips episodes that are already in Jellyfin or in the queue.
- Checks open requests every day and downloads new episodes.
- Shows a progress bar for the download in Jellyfin.
- Opens captchas in a window inside Jellyfin, on a computer or a phone.
- Holds requests for more than 50 episodes until you approve them. You can change the limit.
- Adds new episodes to Jellyfin right away and fetches their metadata.

Movies are not supported.

### Requirements

- Jellyfin 12.4 or newer
- Seerr, connected to Jellyfin. You don't need Sonarr.
- AniWorld-Downloader with its web interface

Tested with Jellyfin 12.4, Seerr 3.5.2 and AniWorld-Downloader 5.8.5.

### Plugins I use

These plugins run next to the bridge on my server. None of them is required. Without Jellyfin Enhanced, you make requests on the Seerr website instead of in Jellyfin.

| Plugin | Version | What it does |
|---|---|---|
| [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced) | 12.20.0.0 | Shows Seerr results in the Jellyfin search, where you can request series right away |
| [Streamyfin](https://github.com/streamyfin/jellyfin-plugin-streamyfin) | 0.71.0.0 | Belongs to the Streamyfin app and sends notifications about new episodes to your phone |
| [Intro Skipper](https://github.com/intro-skipper/intro-skipper) | 12.0.8.0 | Detects intros and skips them |
| [AniDB](https://github.com/jellyfin/jellyfin-plugin-anidb) | 13.0.0.0 | Metadata for anime |
| [TheTVDB](https://github.com/jellyfin/jellyfin-plugin-tvdb) | 24.0.0.0 | Metadata for series |
| [Mind the Gaps](https://github.com/IDisposable/jellyfin-plugin-mindthegaps) | 12.0.11.0 | Shows which movies and episodes are missing from the library |
| [Reports](https://github.com/jellyfin/jellyfin-plugin-reports) | 20.0.0.0 | Reports about the library |
| [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) | 3.0.3.0 | Lets other plugins change the web interface |

### Installation

1. Download the ZIP from [Releases](https://github.com/LostCube/aniworlddl-Jellyfin-bridge/releases).
2. Create a folder called `aniworlddl-Jellyfin-bridge` in Jellyfin's plugin folder and extract the ZIP into it.
3. Restart Jellyfin.

| Jellyfin runs as | Plugin folder |
|---|---|
| Docker, Unraid | `plugins` in the folder that is mounted as `/config` in the container |
| Linux package | `/var/lib/jellyfin/plugins` |
| Windows | `C:\ProgramData\Jellyfin\Server\plugins` |

It should then look like this:

```
plugins/
└── aniworlddl-Jellyfin-bridge/
    ├── Jellyfin.Plugin.AniworldBridge.dll
    └── meta.json
```

To update, replace the two files and restart Jellyfin.

#### From the plugin catalog

This only works while this repository is public. In the Jellyfin dashboard, go to "Plugins", click "Manage Repositories" and add this address:

```
https://raw.githubusercontent.com/LostCube/aniworlddl-Jellyfin-bridge/main/manifest.json
```

The plugin then shows up in the list of available plugins. Restart Jellyfin after installing it.

### Setup

#### 1. Folders in the downloader

The downloader has to write to the folders Jellyfin reads from. In Docker you mount them, for example like this:

```yaml
    volumes:
      - /path/to/media/Anime:/app/Anime
      - /path/to/media/Series:/app/Series
```

Then add a path for each folder in the downloader's settings under "Custom Paths". The folder needs the same name there as in Jellyfin, so `Anime` goes with `Anime`. Pick one path as the default for AniWorld and one for SerienStream.

New episodes of a series you already have go into its folder. If the downloader has no path for that folder, the plugin downloads nothing and gives the reason in its history ("Verlauf").

#### 2. API keys

- Downloader: create one in the settings under "API Keys" with "Read and download". It is shown only once.
- Seerr: you'll find it in the settings under "General".

#### 3. Plugin

Open "aniworlddl-Jellyfin-bridge" in the Jellyfin dashboard, enter both addresses and keys and click "Verbindung testen" (test connection). This saves them too. If Jellyfin runs in Docker, use the server's IP address, not `localhost`.

The plugin skips requests that are already open at this point. Use "Erneut" (again) in the history to pick them up.

### Captchas

If the site asks for a captcha, the person who made the request gets a notice in Jellyfin. Admins see it too, and so does everyone else if you turn that on. You have two minutes per episode. If nobody answers for two episodes in a row, the plugin stops the job so that other downloads don't have to wait. "Captcha lösen" (solve captcha) picks it up again, otherwise the plugin retries the next day.

The notice and the progress bar appear wherever Jellyfin shows its web interface, so in the browser and in the official phone apps (tested on Android). Apps with their own interface, such as those on TVs, don't show them.

Set `ANIWORLD_UBLOCK=1` in the downloader's `.env`, otherwise the first tap often just opens an ad. If you installed the downloader with pip, run `aniworld --setup-ublock` once first.

### Troubleshooting

#### Series not found or matched to the wrong one

Click "Link" in the history and enter the address of the series. A link ending in `/staffel-5` downloads exactly that season.

#### Seasons are split differently

Seerr counts seasons by TMDB or TheTVDB, the sites often count differently. The plugin converts them if the episode counts match. Otherwise it asks for a link to the season.

#### Series is in the library twice

The downloader names new folders after `ANIWORLD_NAMING_TEMPLATE` in its `.env`. The default is `Title (Year) [imdbid-...]`. If your existing folder has a different name, a second one appears next to it. Adjust the template or rename your folder.

#### A deleted request can't be made again

This comes from the cache in Jellyfin Enhanced. Turn on "Disable server-side response cache" there.

#### Anything else

The plugin's history gives the reason for every request. The Jellyfin log has more under `AniworldBridge`.

### Building it yourself

With Docker:

```bash
./build.sh
```

Or with the .NET 10 SDK:

```bash
dotnet test tests
dotnet publish src -c Release
```

The ZIP is then in `dist/`.

For a new version, raise the number in `src/Jellyfin.Plugin.AniworldBridge.csproj`, push, and set the matching tag, for example `v1.0.1.0`. GitHub then builds the release.
