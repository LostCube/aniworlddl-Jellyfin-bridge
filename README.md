# aniworlddl-Jellyfin-bridge

[English](#english) | [Deutsch](#deutsch)

## English

A Jellyfin plugin that passes requests from [Seerr](https://github.com/seerr-team/seerr) to [AniWorld-Downloader](https://github.com/phoenixthrush/AniWorld-Downloader). Whoever requests something sees the progress in Jellyfin. As soon as the first episode is done, the series is in the library.

### Features

- Passes new requests to the downloader automatically. It searches AniWorld first, then SerienStream. Anime is never downloaded from SerienStream.
- Skips episodes that are already in Jellyfin or in the queue.
- Checks open requests every day and downloads new episodes.
- Downloads movies, if you turn that on. Whoever requested one chooses between streaming quality right away and good quality, which you add by hand.
- Marks finished downloads as available in Seerr, even if Seerr counts the seasons differently from AniWorld.
- Shows a progress bar for the download in Jellyfin.
- Opens captchas in a window inside Jellyfin, on a computer or a phone.
- Finds episodes that are missing in the middle of a season and downloads them when you click.
- Finds episodes without German audio and adds it to the existing file, as soon as the site has it. You choose which track is the default.
- Holds requests for more than 50 episodes until you approve them. You can change the limit.
- Adds new episodes to Jellyfin right away and fetches their metadata.
- Shows finished series as available instead of "Coming Soon" on the requests page of Jellyfin Enhanced.
- Comes in English and German.

### Requirements

- Jellyfin 12.4 or newer
- Seerr, connected to Jellyfin. You don't need Sonarr or Radarr.
- AniWorld-Downloader with its web interface
- Optional: [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced), if you want to request series and movies directly in Jellyfin

Tested with Jellyfin 12.4, Seerr 3.5.2 and AniWorld-Downloader 5.8.7.

### Installation

1. Download the ZIP from [Releases](https://github.com/LostCube/aniworlddl-Jellyfin-bridge/releases).
2. Create a folder called `aniworlddl-Jellyfin-bridge` in Jellyfin's plugin folder and extract the ZIP into it.
3. Restart Jellyfin.

| Jellyfin runs as | Plugin folder |
|---|---|
| Docker | `plugins` in the folder that is mounted as `/config` in the container |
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
      - /path/to/media/Movies:/app/Movies
```

Then add a path for each folder in the downloader's settings under "Custom Paths". The folder needs the same name there as in Jellyfin, so `Anime` goes with `Anime`. Pick one path as the default for AniWorld and one for SerienStream. If you want movies, make your movie folder the default for FilmPalast, MegaKino and Filmo.

New episodes of a series you already have go into its folder. If the downloader has no path for that folder, the plugin downloads nothing and gives the reason in its history.

#### 2. API keys

- Downloader: create one in the settings under "API Keys" with "Read and download". It is shown only once.
- Seerr: you'll find it in the settings under "General".

#### 3. Plugin

Open "aniworlddl-Jellyfin-bridge" in the Jellyfin dashboard, enter both addresses and keys and click "Test connection". This saves them too. If Jellyfin runs in Docker, use the server's IP address, not `localhost`. The plugin starts in English, "Plugin language" at the top switches it to German.

The plugin skips requests that are already open at this point. Use "Retry" in the history to pick them up.

### Movies

Movies are off at first. Under "Movie requests" in the settings you choose what happens with them:

- **Ask for the quality every time:** Whoever requested the movie gets a question in Jellyfin. "Streaming quality" downloads it right away. "Good quality" means the plugin leaves it alone. The request stays open in Seerr until you add the movie by hand. If there is no answer after an hour, admins are asked too. You can also choose in the history.
- **Always use the downloader:** Every movie is downloaded without asking.

The plugin searches FilmPalast, MegaKino and Filmo, for anime also the movies on AniWorld. If a download fails, the next attempt uses another site. Requests in 4K are never passed on, because the sites don't have that quality.

The finished file is named after the title on TMDB, so that Jellyfin recognizes the movie. If it is much shorter or longer than the movie should be, the history says so.

Movie requests that came in while this was off and are still open are included. If Seerr is connected to Radarr, leave movies off. Seerr passes approved movies on to Radarr as well, and you would get them twice.

### Finished downloads in Seerr

Seerr only marks a season as available if Jellyfin has the same season with the same number of episodes. Anime is often split differently: "Oshi no Ko" is one season with 35 episodes on TMDB, but three seasons on AniWorld. The plugin compares both and marks in Seerr what is complete. This also works for downloads you started in the downloader yourself.

A season that is still running counts as available once all episodes released so far are there. New ones still follow automatically. If a series has more seasons than you have, Seerr shows it as partially available.

Every night Seerr checks whether everything still exists in Jellyfin. If a season has a different number there, Seerr takes the mark away again. The plugin restores it within an hour.

### Captchas

If the site asks for a captcha, the person who made the request gets a notice in Jellyfin. Admins see it too, and so does everyone else if you turn that on. You have two minutes per episode. If nobody answers for two episodes in a row, the plugin stops the job so that other downloads don't have to wait. "Solve captcha" picks it up again, otherwise the plugin retries the next day.

The notice and the progress bar appear wherever Jellyfin shows its web interface, so in the browser and in the official phone apps (tested on Android). Apps with their own interface, such as those on TVs, don't show them.

Set `ANIWORLD_UBLOCK=1` in the downloader's `.env`, otherwise the first tap often just opens an ad. If you installed the downloader with pip, run `aniworld --setup-ublock` once first.

### Missing episodes

In the settings of the plugin, "Find gaps" lists episodes that are missing in the middle of a season, also for series nobody requested. This only looks at Jellyfin. "Download" then searches the site and fetches what is missing, the history shows how it goes.

A file with two episodes can show up as a gap if its name does not say so. `S01E03-E04` is recognized.

### Missing audio

"Find missing audio" lists episodes that lack the language set under "Language of episodes and movies", for example because a season was only available with subtitles at first. "Download" adds the audio to one sample episode. Watch a moment of it with the new audio track. "Approve" in the history then adds it to the others.

The downloader puts the audio into the existing file. The original audio stays, so you can switch back if the new one is out of sync in an episode. Subtitles that are part of the picture stay visible. Because the file changes, Jellyfin lists these episodes under "Recently Added" again.

Afterwards the new audio is the default, so Jellyfin plays it on its own. If the original audio should stay the default, change "Default audio track" in the settings first. The plugin edits a few bytes at the start of the file for this, so Jellyfin needs write access to the folder.

Anyone who prefers the other track sets the preferred audio language in their Jellyfin profile under "Playback" and turns off "Play default audio track regardless of language".

This only works if the file and its folder are named the way the downloader would name them today. All others stay as they are, because the downloader would create second files. Episodes whose file does not name a language are not listed. What the site does not have yet is checked again every week.

### History

The history lists every request and what happened to it. "Delete" removes a single entry, "Clear history" everything that is settled. Files and requests in Seerr are not touched.

As long as a request exists in Seerr, the plugin remembers it even without an entry, so nothing is downloaded twice. The entry comes back as soon as there is something new, for example the next episode. Entries for missing episodes or missing audio are gone for good, the plugin then stops trying. You can search for them again at any time.

### Troubleshooting

#### Not found or matched to the wrong one

Click "Link" in the history and enter the address of the series or movie. A link ending in `/staffel-5` downloads exactly that season. A wrong download that is still running stops.

#### Seasons are split differently

Seerr counts seasons by TMDB or TheTVDB, the sites often count differently. The plugin converts them if the episode counts match. Otherwise it asks for a link to the season.

If Jellyfin already has a season under the same number that is counted differently, the plugin downloads nothing and explains it in the history. A link to the season, for example ending in `/staffel-3`, tells it which one you mean.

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

### License

The plugin is licensed under the [GPLv3](LICENSE).

## Deutsch

Ein Jellyfin-Plugin, das Anfragen aus [Seerr](https://github.com/seerr-team/seerr) an den [AniWorld-Downloader](https://github.com/phoenixthrush/AniWorld-Downloader) weitergibt. Wer etwas anfragt, sieht den Fortschritt in Jellyfin. Sobald die erste Folge fertig ist, steht die Serie in der Bibliothek.

### Funktionen

- Gibt neue Anfragen automatisch an den Downloader weiter. Gesucht wird zuerst auf AniWorld, danach auf SerienStream. Anime werden nie über SerienStream geladen.
- Überspringt Folgen, die schon in Jellyfin oder in der Warteschlange sind.
- Prüft offene Anfragen täglich und lädt neue Folgen nach.
- Lädt auf Wunsch auch Filme. Wer einen anfragt, wählt zwischen Streaming-Qualität sofort und guter Qualität, die du von Hand besorgst.
- Hakt fertige Downloads in Seerr ab, auch wenn Seerr die Staffeln anders zählt als AniWorld.
- Zeigt in Jellyfin einen Balken mit dem Stand des Downloads.
- Öffnet Captchas in einem Fenster in Jellyfin, am PC und am Handy.
- Findet Folgen, die mitten in einer Staffel fehlen, und lädt sie auf Klick.
- Findet Folgen ohne deutsche Tonspur und ergänzt sie in der vorhandenen Datei, sobald es sie gibt. Welche Spur Standard ist, legst du fest.
- Hält Anfragen mit mehr als 50 Folgen an, bis du sie genehmigst. Die Grenze lässt sich ändern.
- Liest neue Folgen gleich in Jellyfin ein und holt die Metadaten.
- Zeigt fertige Serien auf der Anfragen-Seite von Jellyfin Enhanced als verfügbar statt als „Demnächst“.
- Gibt es auf Deutsch und Englisch.

### Voraussetzungen

- Jellyfin 12.4 oder neuer
- Seerr, mit Jellyfin verbunden. Sonarr und Radarr brauchst du nicht.
- AniWorld-Downloader mit Weboberfläche
- Optional: [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced), wenn du Serien und Filme direkt in Jellyfin anfragen willst

Getestet mit Jellyfin 12.4, Seerr 3.5.2 und AniWorld-Downloader 5.8.7.

### Installation

1. Lade das ZIP unter [Releases](https://github.com/LostCube/aniworlddl-Jellyfin-bridge/releases) herunter.
2. Lege im Plugin-Ordner von Jellyfin einen Ordner `aniworlddl-Jellyfin-bridge` an und entpacke das ZIP dort hinein.
3. Starte Jellyfin neu.

| Jellyfin läuft als | Plugin-Ordner |
|---|---|
| Docker | `plugins` in dem Ordner, der im Container unter `/config` eingebunden ist |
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
      - /pfad/zu/medien/Filme:/app/Filme
```

Lege danach in den Einstellungen des Downloaders unter „Eigene Pfade“ für jeden Ordner einen Pfad an. Der Ordner muss dort genauso heißen wie in Jellyfin, also `Anime` zu `Anime`. Einen Pfad wählst du als Standard für AniWorld, einen für SerienStream. Willst du auch Filme, mach deinen Filmordner zum Standard für FilmPalast, MegaKino und Filmo.

Neue Folgen einer vorhandenen Serie landen in deren Ordner. Fehlt dafür der Pfad im Downloader, lädt das Plugin nichts und nennt im Verlauf den Grund.

#### 2. API-Schlüssel

- Downloader: Lege ihn in den Einstellungen unter „API-Schlüssel“ mit „Lesen und herunterladen“ an. Er wird nur einmal angezeigt.
- Seerr: Er steht in den Einstellungen unter „Allgemein“.

#### 3. Plugin

Öffne in der Jellyfin-Verwaltung „aniworlddl-Jellyfin-bridge“. Die Seite ist am Anfang auf Englisch, ganz oben stellst du sie unter „Plugin language“ auf Deutsch um. Trag dann beide Adressen und Schlüssel ein und klick auf „Verbindung testen“. Das speichert auch. Läuft Jellyfin in Docker, nimm die IP-Adresse des Servers und nicht `localhost`.

Anfragen, die zu diesem Zeitpunkt schon offen sind, überspringt das Plugin. Mit „Erneut“ im Verlauf holst du sie nach.

### Filme

Filme sind am Anfang ausgeschaltet. In den Einstellungen legst du unter „Filmanfragen“ fest, was mit ihnen passiert:

- **Jedes Mal nach der Qualität fragen:** Wer den Film angefragt hat, bekommt in Jellyfin eine Frage. „Streaming-Qualität“ lädt ihn sofort. Bei „Gute Qualität“ lässt das Plugin die Finger davon. Die Anfrage bleibt in Seerr offen, bis du den Film von Hand ablegst. Kommt eine Stunde lang keine Antwort, werden auch Admins gefragt. Im Verlauf kannst du ebenfalls wählen.
- **Immer über den Downloader laden:** Jeder Film wird ohne Rückfrage geladen.

Gesucht wird auf FilmPalast, MegaKino und Filmo, bei Anime auch unter den Filmen auf AniWorld. Scheitert ein Download, nimmt der nächste Versuch eine andere Seite. Anfragen in 4K gibt das Plugin nie weiter, weil die Seiten diese Qualität nicht haben.

Die fertige Datei bekommt den Titel von TMDB als Namen, damit Jellyfin den Film erkennt. Ist sie viel kürzer oder länger, als der Film sein müsste, steht das im Verlauf.

Filmanfragen, die vorher kamen und noch offen sind, kommen beim Einschalten mit dran. Ist in Seerr ein Radarr eingetragen, lass Filme aus. Seerr gibt genehmigte Filme auch an Radarr weiter, du bekämst sie also doppelt.

### Fertige Downloads in Seerr

Seerr hakt eine Staffel nur ab, wenn in Jellyfin dieselbe Staffel mit derselben Zahl an Folgen liegt. Anime sind oft anders eingeteilt: „Oshi no Ko“ ist bei TMDB eine Staffel mit 35 Folgen, auf AniWorld sind es drei Staffeln. Das Plugin vergleicht beides und hakt in Seerr ab, was vollständig ist. Das gilt auch für Downloads, die du im Downloader selbst gestartet hast.

Eine laufende Staffel gilt als verfügbar, sobald alle bisher erschienenen Folgen da sind. Neue kommen weiter automatisch. Hat eine Serie mehr Staffeln als du, zeigt Seerr sie als teilweise verfügbar.

Seerr prüft jede Nacht, ob alles noch in Jellyfin liegt. Hat eine Staffel dort eine andere Nummer, nimmt es den Haken wieder weg. Das Plugin setzt ihn innerhalb einer Stunde neu.

### Captchas

Fragt die Seite nach einem Captcha, bekommt der Anfragende in Jellyfin einen Hinweis. Admins sehen ihn auch, auf Wunsch alle Nutzer. Pro Folge hast du zwei Minuten Zeit. Antwortet zwei Folgen lang niemand, hält das Plugin den Auftrag an, damit andere Downloads nicht warten. Mit „Captcha lösen“ geht es weiter, sonst versucht es das Plugin am nächsten Tag noch einmal.

Hinweis und Balken erscheinen überall, wo Jellyfin seine Weboberfläche zeigt, also im Browser und in den offiziellen Handy-Apps (getestet unter Android). Apps mit eigener Oberfläche, etwa auf dem Fernseher, zeigen sie nicht.

Setze in der `.env` des Downloaders `ANIWORLD_UBLOCK=1`, sonst öffnet das erste Antippen oft nur Werbung. Hast du den Downloader mit pip installiert, führe vorher einmal `aniworld --setup-ublock` aus.

### Fehlende Folgen

In den Einstellungen des Plugins listet „Nach Lücken suchen“ Folgen auf, die mitten in einer Staffel fehlen, auch bei Serien, die nie angefragt wurden. Das sieht nur in Jellyfin nach. „Laden“ sucht dann auf der Seite und holt, was fehlt. Der Stand steht im Verlauf.

Eine Datei mit zwei Folgen kann als Lücke erscheinen, wenn ihr Name das nicht verrät. `S01E03-E04` wird erkannt.

### Fehlende Tonspur

„Nach fehlender Tonspur suchen“ listet Folgen auf, denen die Sprache unter „Sprache der Folgen und Filme“ fehlt, etwa weil es eine Staffel anfangs nur mit Untertiteln gab. „Laden“ ergänzt den Ton zuerst bei einer Probefolge. Sieh sie dir kurz mit der neuen Tonspur an. „Genehmigen“ im Verlauf ergänzt dann die übrigen.

Der Downloader fügt den Ton in die vorhandene Datei ein. Der Originalton bleibt, du kannst also zurückschalten, falls der neue bei einer Folge versetzt ist. Fest ins Bild eingebaute Untertitel bleiben sichtbar. Weil sich die Datei ändert, führt Jellyfin diese Folgen wieder unter „Kürzlich hinzugefügt“.

Danach ist die neue Tonspur Standard, Jellyfin spielt sie also von selbst. Soll der Originalton Standard bleiben, stell das vorher in den Einstellungen unter „Standardtonspur“ um. Das Plugin ändert dafür ein paar Byte am Anfang der Datei, Jellyfin muss also in den Ordner schreiben dürfen.

Wer lieber die andere Spur hört, stellt in seinem Jellyfin-Profil unter „Wiedergabe“ die bevorzugte Audiosprache ein und schaltet „Standardtonspur unabhängig von der Sprache abspielen“ aus.

Es geht nur, wenn Datei und Ordner so heißen, wie der Downloader sie heute nennen würde. Alle anderen bleiben, wie sie sind, weil er sonst zweite Dateien anlegen würde. Folgen ohne Sprachangabe in der Datei erscheinen nicht in der Liste. Was es auf der Seite noch nicht gibt, wird jede Woche neu geprüft.

### Verlauf

Im Verlauf steht jede Anfrage und was daraus geworden ist. „Löschen“ entfernt einen einzelnen Eintrag, „Verlauf leeren“ alles, was erledigt ist. Dateien und Anfragen in Seerr bleiben unberührt.

Solange es eine Anfrage in Seerr gibt, merkt sich das Plugin sie auch ohne Eintrag, damit nichts doppelt geladen wird. Der Eintrag kommt wieder, sobald es etwas Neues gibt, zum Beispiel die nächste Folge. Einträge zu fehlenden Folgen oder Tonspuren sind endgültig weg, das Plugin versucht es dann nicht weiter. Du kannst jederzeit neu danach suchen.

### Wenn etwas nicht klappt

#### Nicht gefunden oder falsch zugeordnet

Klick im Verlauf auf „Link“ und trag die Adresse der Serie oder des Films ein. Ein Link mit `/staffel-5` am Ende lädt genau diese Staffel. Läuft noch ein falscher Download, hält er an.

#### Staffeln sind anders eingeteilt

Seerr zählt nach TMDB oder TheTVDB, die Seiten oft anders. Das Plugin rechnet um, wenn die Folgenzahlen zusammenpassen. Sonst bittet es um einen Link zur Staffel.

Liegt in Jellyfin unter derselben Nummer schon eine anders gezählte Staffel, lädt das Plugin nichts und erklärt es im Verlauf. Ein Link zur Staffel, zum Beispiel mit `/staffel-3` am Ende, legt fest, welche gemeint ist.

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

### Lizenz

Das Plugin steht unter der [GPLv3](LICENSE).
