# Änderungen / Changelog

Alle Neuerungen dieses Forks ([merlin2105/orbit-file-manager](https://github.com/merlin2105/orbit-file-manager)), neueste zuerst. Sie betreffen die Linux-Version.
Everything new in this fork, newest first. The changes are in the Linux version. Downloads: [Releases](https://github.com/merlin2105/orbit-file-manager/releases).

## 1.0.19 – 2027-01-02

### Deutsch

**Neu**
- **Theme-Editor:** Ein Stift an jedem Theme öffnet den Editor. Jede Farbe ist mit ihrer Nummer aufgelistet und lässt sich dunkler oder heller schieben oder ganz neu wählen. Beim gerade benutzten Theme siehst du jede Änderung sofort im ganzen Programm.
- **Eigene Themes:** Gespeichert wird immer unter eigenem Namen, das Original bleibt unverändert. Deine Themes stehen in den Einstellungen unter *Eigene Themes* und lassen sich dort bearbeiten, exportieren, importieren und löschen.
- **Speicheranalyse, Galaxie-Zoom:** Das Mausrad fliegt zu der Stelle unter dem Mauszeiger, vorbei an Sternen mit Schweif. Aus der Nähe werden auch die Namen kleiner Ordner lesbar. Ziehen am freien Platz (oder überall mit der mittleren Maustaste) verschiebt die Ansicht, der Knopf *Übersicht* fliegt zurück.
- **Speicheranalyse, Sammelzone:** Ziehe Blasen nach unten links, auch aus mehreren Ordnern. Jede zeigt beim Überfahren alle Angaben und lässt sich mit dem roten x wieder herausnehmen. Der rote Mülleimer fragt, ob alles in den Papierkorb soll oder endgültig gelöscht wird.
- **Speicheranalyse, neues Aussehen:** Glaskugeln, deren Farbe die Größe zeigt, von Türkis (klein) bis Orange (groß).

**Schneller**
- **Speicheranalyse:** liest Ordner schneller ein. In unseren Messungen dauerte es ein Viertel bis zwei Drittel weniger lang.
- **Kopieren** innerhalb eines Laufwerks mit Btrfs oder XFS geht sofort und belegt zunächst keinen zusätzlichen Platz.
- **Volle Ordner:** Die Dateiliste bleibt flüssig, auch während viele Dateien dazukommen. Große Auswahlen werden schnell wiederhergestellt.

**Behoben**
- **Speicheranalyse zeigte zu viel an:** Jetzt zählt der wirklich belegte Platz. Dateien mit mehreren Namen (Hardlinks) zählen nur einmal, und Dateien mit Lücken nur mit dem, was sie belegen. Ordner ohne Leserecht werden gemeldet, statt stillschweigend zu fehlen.
- **Netzlaufwerke, die nicht antworten,** frieren das Fenster nicht mehr ein. Die Seitenleiste zeigt „antwortet nicht“.
- **Hauptfenster** wird bei skalierten Bildschirmen nicht mehr von Start zu Start etwas breiter.
- **Einstellungsfenster:** kein farbiger Rand mehr nach einem Theme-Wechsel.

**Grenzen**
- Endgültig Gelöschtes lässt sich nicht wiederherstellen. Der Benutzerordner und Ordner mit eingehängten Laufwerken lassen sich nicht in die Sammelzone ziehen.
- Die Speicheranalyse zeigt die 23 größten Einträge eines Ordners einzeln, der Rest steht unter „Weitere Elemente“. Andere eingehängte Laufwerke zählen nicht mit.
- Auf anderen Dateisystemen als Btrfs und XFS dauert Kopieren so lange wie bisher.
- Getestet wurde diese Version unter KDE Plasma und in einer nachgebildeten Sitzung, nicht unter GNOME oder Hyprland.

### English

**New**
- **Theme editor:** a pencil on every theme opens the editor. It lists every colour with its number; make it darker or lighter, or choose a new one. With the theme you are using, every change shows in the whole app at once.
- **Own themes:** they are always saved under a name of their own, the original stays as it is. You find them in Settings under *Own themes*, where you can edit, export, import and delete them.
- **Disk space, galaxy zoom:** the mouse wheel flies to where the pointer is, past stars with trails. Close up, the names of small folders can be read too. Dragging the free space (or anywhere with the middle button) moves the view, and the *Overview* button flies back.
- **Disk space, collection:** drag bubbles to the lower left, from several folders if you like. Each shows its details when you point at it, and its red x takes it out again. The red bin asks whether to move everything to the Trash or delete it for good.
- **Disk space, new look:** glass balls whose colour shows the size, from teal (small) to orange (big).

**Faster**
- **Disk space:** folders are read faster. In our measurements it took between a quarter and two thirds less time.
- **Copying** within a drive that uses Btrfs or XFS is instant and takes no extra space at first.
- **Busy folders:** the file list stays smooth while many files are being added. Large selections are restored quickly.

**Fixed**
- **Disk space showed too much:** it now counts the space really used. Files with several names (hard links) count once, and files with holes only with what they take up. Folders without read permission are reported instead of silently missing.
- **Network drives that don't answer** no longer freeze the window. The sidebar says "not responding".
- **Main window:** no longer gets a little wider from start to start on scaled displays.
- **Settings window:** no coloured margin any more after changing the theme.

**Limits**
- What was deleted for good can't be restored. The home folder and folders with mounted drives can't be put into the collection.
- Disk space shows the 23 biggest items of a folder one by one, the rest is under "Other items". Other mounted drives are not counted.
- On file systems other than Btrfs and XFS, copying takes as long as before.
- This version was tested on KDE Plasma and in a simulated session, not on GNOME or Hyprland.

## 1.0.18 – 2027-01-02

### Deutsch

**Wichtig:** Diese Version behebt mehrere Fehler, durch die Dateien verloren gehen konnten. Das Update ist allen empfohlen.

**Neu**
- **Einstellungsfenster neu gestaltet:** schwebendes Fenster mit runden Ecken und Schatten, an allen Ecken und Kanten ziehbar. Der Inhalt passt sich an, die Größe wird gemerkt.
- **Neue Kategorien *Ansicht* und *Seitenleiste*** in den Einstellungen. Vieles, was bisher unter *Allgemein* stand, ist dorthin umgezogen, auch „Zuletzt hinzugefügt“ und Git.
- **Git-Status erklärt:** Ein „i“ in den Einstellungen erklärt die Farben, und beim Zeigen auf ein Element steht dort, warum es einen Punkt hat.
- **Nachfrage beim Beenden**, wenn noch Dateien kopiert oder hochgeladen werden.
- **Umwandeln lässt sich abbrechen.** Die unfertige Datei wird entfernt.

**Schutz vor Datenverlust und Sicherheit**
- **Ersetzen:** Die alte Datei bleibt, bis die neue vollständig kopiert ist. Ein ersetzter Ordner kommt in den Papierkorb.
- **Kopieren, Verschieben, Löschen:** Eine fehlerhafte Datei stoppt nicht mehr den ganzen Vorgang. Verknüpfungen werden beim Löschen nicht mehr verfolgt, und ein Ordner lässt sich nicht mehr in sich selbst kopieren.
- **Archive entpacken:** fragt vor dem Überschreiben (Ersetzen, Überspringen, Beide behalten) und schreibt nie außerhalb des Zielordners. Rechte, Datum und Verknüpfungen aus TAR-Archiven bleiben erhalten.
- **Dateien auf Servern (SFTP):** Bricht ein Upload ab, bleibt die alte Datei heil. Änderungen, die den Server nicht erreicht haben, werden später erneut angeboten.
- **Defekte Einstellungsdatei:** Orbit lädt den letzten funktionierenden Stand und hebt die defekte Datei auf.
- **Dienste im Kontextmenü:** Dateinamen können keine Befehle mehr auslösen.

**Schneller**
- **Suche:** Cloud- und Netzlaufwerke werden nicht mehr komplett eingelesen.
- **Zeitraubendes läuft im Hintergrund:** Umbenennen und neue Ordner auf Servern frieren das Fenster nicht mehr ein.

**Behoben**
- **Umbenennen:** mehrere Ordner auf einmal, Nummernfolgen (1→2, 2→3) und reine Groß-/Kleinschreibung. „Rückgängig“ stellt auch die Stichwörter wieder her. Eine Änderung im Ordner unterbricht die Eingabe nicht mehr.
- **Suche:** Neue und gelöschte Dateien erscheinen sofort, auch wenn Orbit zwischendurch geschlossen war. Die Auswahl springt nicht mehr.
- **Textsuche in Bildern und PDFs:** bleibt nicht mehr hängen, und der Fortschritt geht nicht mehr verloren.
- **Fotos und Videos:** Fotos mit Drehinformation werden richtig herum angezeigt und umgewandelt. Videos mit ungeraden Maßen lassen sich in MP4 umwandeln. Blende, Belichtung und Brennweite sind lesbar.
- **Musik:** startet mit dem gewählten Titel und endet mit dem Fenster.
- **Ansicht:** Baumansicht, Pfeiltasten bei Gruppen, geteilte Ansicht, Ordnergrößen und Arbeitsbereiche. Filter- und Ansichtsnamen sind jetzt auch auf Deutsch.
- **Git-Punkte:** auch bei Namen mit Umlauten und in neuen Ordnern, und sie bleiben aktuell.
- **Fenster wachsen nicht mehr** bei jedem Öffnen um die Höhe einer Titelleiste.
- **`orbit .`** und andere relative Pfade öffnen den richtigen Ordner. Ein Sprachwechsel startet Orbit zuverlässig neu.
- **Netzwerk:** SMB- und WebDAV-Anmeldung, Verwechslung ähnlich benannter Freigaben, genug Zeit für die Frage nach dem Server-Schlüssel.
- **Datei-Dialog für andere Apps:** Orbit ändert nur noch den Dialog und lässt die übrigen Portal-Einstellungen des Desktops in Ruhe. Alte Einträge werden beim Update ersetzt.
- **Dropzone** behält Einträge, auch wenn ein Laufwerk gerade fehlt.

**Grenzen**
- Dateien auf Cloud- und Netzlaufwerken, auch in per FUSE eingehängten verschlüsselten Ordnern, findet nur noch die Suche „ab hier“ im jeweiligen Ordner.
- Änderungen außerhalb des eigenen Home-Ordners erscheinen in der Suche spätestens nach 24 Stunden.
- Beim Abmelden beendet sich Orbit nur unter KDE Plasma immer ohne Nachfrage. Auf anderen Desktops kann sie erscheinen, wenn noch etwas läuft.
- Die Warnung vor offenen Cloud-Uploads erfasst keine rclone-Dienste vom Typ `alias`.
- SMB, WebDAV, echte Cloud-Anbieter sowie GNOME und Hyprland wurden für diese Version nur nachgebildet getestet.

### English

**Important:** this version fixes several bugs that could lose files. Everyone should update.

**New**
- **Settings window redesigned:** a floating window with rounded corners and a shadow, resizable from every corner and edge. Its content adapts and its size is remembered.
- **New categories *View* and *Sidebar*** in Settings. Much of what used to be under *General* has moved there, including "Recently added" and Git.
- **Git status explained:** an "i" in Settings explains the colours, and pointing at an item says why it has a dot.
- **A question before quitting** while files are still being copied or uploaded.
- **Conversions can be cancelled.** The unfinished file is removed.

**Protection against data loss, and security**
- **Replacing:** the old file stays until the new one is copied completely. A replaced folder goes to the Trash.
- **Copying, moving, deleting:** one failing file no longer stops the whole operation. Deleting no longer follows links, and a folder can't be copied into itself any more.
- **Extracting archives:** asks before overwriting (Replace, Skip, Keep both) and never writes outside the target folder. Permissions, dates and links from TAR archives are kept.
- **Files on servers (SFTP):** if an upload breaks off, the old file stays intact. Changes that didn't reach the server are offered again later.
- **Damaged settings file:** Orbit loads the last working settings and keeps the damaged file.
- **Services in the context menu:** file names can no longer trigger commands.

**Faster**
- **Search:** cloud and network drives are no longer read in completely.
- **Slow work runs in the background:** renaming and creating folders on servers no longer freezes the window.

**Fixed**
- **Renaming:** several folders at once, number chains (1→2, 2→3) and changes of upper/lower case only. Undo also restores tags. A change in the folder no longer interrupts typing.
- **Search:** new and deleted files show up at once, even if Orbit was closed in between. The selection no longer jumps.
- **Text search in pictures and PDFs:** no longer hangs or loses its progress.
- **Photos and videos:** photos with rotation information are shown and converted the right way up. Videos with odd dimensions can be converted to MP4. Aperture, exposure and focal length are readable.
- **Music:** starts with the chosen track and ends with the window.
- **Views:** tree view, arrow keys with groups, split view, folder sizes and workspaces. Filter and view names are now translated into German too.
- **Git dots:** also for names with special characters and in new folders, and they stay up to date.
- **Windows no longer grow** by the height of a title bar each time they open.
- **`orbit .`** and other relative paths open the right folder. Changing the language restarts Orbit reliably.
- **Network:** SMB and WebDAV login, shares with similar names being mixed up, enough time for the server key question.
- **File dialog for other apps:** Orbit changes only the dialog and leaves the desktop's other portal settings alone. Old entries are replaced when you update.
- **Dropzone** keeps its entries even while a drive is missing.

**Limits**
- Files on cloud and network drives, including encrypted folders mounted through FUSE, are found only by searching "from here" inside that folder.
- Changes outside your home folder show up in search within 24 hours.
- Only on KDE Plasma does Orbit always quit without asking when you log out. Other desktops may show the question if something is still running.
- The warning about pending cloud uploads doesn't cover rclone remotes of the type `alias`.
- SMB, WebDAV, real cloud providers, GNOME and Hyprland were only tested with stand-ins for this version.

## 1.0.17 – 2027-01-02

### Deutsch

**Neu**
- **Cloud-Dienste über rclone:** ein gemeinsamer Bereich zum Hinzufügen, Einhängen und Löschen, mit Anleitungen für Google Drive, Dropbox, OneDrive, pCloud, MEGA, Proton Drive, Nextcloud, S3 und viele weitere.
- **Befehlspalette** (Strg+Umschalt+P): alle Befehle per Tastatur suchen und ausführen.
- **Intelligente Ordner:** gespeicherte Suchen in der Seitenleiste, mit drei Vorlagen zum Start.
- **Arbeitsbereiche:** offene Tabs unter einem Namen speichern und später wieder öffnen.
- **Mini-Terminal** (Strg+`): eingebettete Konsole, die dem offenen Ordner folgt.
- **Offline-Textsuche in PDFs und Screenshots:** läuft nur auf dem eigenen Rechner. Texterkennung in Bildern braucht `tesseract`.
- **Duplikat-Finder:** findet doppelte Dateien per SHA-256 und legt ausgewählte in den Papierkorb.
- **Ordner-Abgleich:** unterschiedliche Ordner der geteilten Ansicht beidseitig oder in eine Richtung angleichen.
- **Git-Status:** lokaler Branch und Statuspunkte an Dateien und Ordnern, abschaltbar.
- **SHA-256 in den Eigenschaften:** Prüfsumme berechnen und vergleichen.
- **Bilder in der Vorschau bearbeiten:** drehen, zuschneiden, EXIF-Daten entfernen. Braucht ImageMagick.
- **PDF-Vorschau mit Blättern**.
- **Aktive Filter als Chips** über der Dateiliste, einzeln entfernbar.
- **Gruppen ein- und ausklappen**, einzeln oder alle zusammen.
- **Dateivorgänge anhalten und fortsetzen**, Zielordner direkt öffnen.
- **„Zuletzt hinzugefügt“ mit Unterordnern:** zeigt auf Wunsch auch neue Dateien aus allen Unterordnern oben an. Einstellungen › Allgemein › *Unterordner einbeziehen*, standardmäßig aus.

**Verbessert**
- **Speichern und Öffnen aus dem Browser:** feste Leiste am unteren Rand mit Dateiname, Zielordner und Rückfrage vor dem Ersetzen.
- **Video-Vorschau direkt im Fenster**, auch unter Wayland. Braucht ffmpeg, für den Ton `mpv`.
- **Große Cloud-Ordner:** Laden lässt sich abbrechen, und Ordnergrößen werden dort nicht mehr rekursiv berechnet.
- **Von Orbit eingehängte Cloud-Dienste** stehen nur noch unter Netzwerk, nicht doppelt unter Laufwerke.

**Behoben**
- **„Im Ordner anzeigen“ aus Browsern und anderen Apps** holt ein minimiertes Orbit wieder nach vorn. Unter Wayland geht das nur mit KDE Plasma.
- **`install.sh --default`** richtet „Im Ordner anzeigen“ jetzt genauso ein wie der Schalter in den Einstellungen. Es wirkt sofort, ohne neue Anmeldung.

### English

**New**
- **Cloud services through rclone:** one place to add, mount and delete them, with guides for Google Drive, Dropbox, OneDrive, pCloud, MEGA, Proton Drive, Nextcloud, S3 and many more.
- **Command palette** (Ctrl+Shift+P): find and run every command from the keyboard.
- **Smart folders:** saved searches in the sidebar, with three presets to start with.
- **Workspaces:** save the open tabs under a name and reopen them later.
- **Mini terminal** (Ctrl+`): a built-in shell that follows the open folder.
- **Offline text search in PDFs and screenshots:** runs only on your computer. Reading text in pictures needs `tesseract`.
- **Duplicate finder:** finds identical files by SHA-256 and moves the ones you pick to the Trash.
- **Folder sync:** bring the two split-view folders in line, both ways or in one direction.
- **Git status:** local branch and status dots on files and folders; can be turned off.
- **SHA-256 in Properties:** calculate and compare checksums.
- **Edit pictures in the preview:** rotate, crop, remove EXIF data. Needs ImageMagick.
- **Page through PDFs** in the preview.
- **Active filters as chips** above the file list, removable one by one.
- **Collapse and expand groups**, one at a time or all together.
- **Pause and resume file operations**, and open the target folder directly.
- **"Recently added" with subfolders:** can also list new files from all subfolders at the top. Settings › General › *Include subfolders*, off by default.

**Improved**
- **Saving and opening from the browser:** a fixed bar at the bottom with file name, target folder and a question before replacing.
- **Video preview right in the window**, on Wayland too. Needs ffmpeg, and `mpv` for sound.
- **Large cloud folders:** loading can be cancelled, and folder sizes are no longer added up recursively there.
- **Cloud services mounted by Orbit** are listed only under Network, no longer under Drives as well.

**Fixed**
- **"Show in folder" from browsers and other apps** brings a minimised Orbit back to the front. On Wayland this works only on KDE Plasma.
- **`install.sh --default`** now sets up "Show in folder" exactly like the switch in Settings, and it works at once without logging in again.

## 1.0.16 – 2027-01-01

### Deutsch
- Neues Standard-Theme **Merlin Dark** und helles Theme **Merlin Light**, mit Farbverlauf passend zu den Merlin-Icons.
- Verlaufs-Akzente für Überschriften, aktiven Seitenleisten-Eintrag, Balken und Tabs (nur bei den Merlin-Themes).
- Alle Screenshots neu aufgenommen.

### English
- New default theme **Merlin Dark** and light theme **Merlin Light**, with a gradient that matches the Merlin icons.
- Gradient accents on headings, the active sidebar entry, bars and tabs (Merlin themes only).
- All screenshots retaken.

## 1.0.15 – 2027-01-01

### Deutsch
- Eigenes Icon-Paket **Merlin**, Standard bei Neuinstallationen.
- Bereich **„In den letzten … Min. hinzugefügt“** oben in der Dateiliste, Zeitspanne einstellbar.
- **Aktivitäten** ersetzen „Dateivorgänge“: neue Karte in der Seitenleiste und eigenes Fenster.
- Roter Mülleimer in der Suche setzt Text und Filter zurück.
- Mehrere Google-Drive-Profile getrennt auswählen und einhängen.
- Dezente Umrandung der Pfadleiste.
- Behoben: Die Zähler unten rechts zählen keine Überschriften mehr mit.

### English
- Own icon pack **Merlin**, the default on new installs.
- **"Added in the last … min"** section at the top of the file list, with an adjustable time window.
- **Activity** replaces "File operations": new sidebar card and its own window.
- A red bin in the search box clears text and filters.
- Several Google Drive profiles can be picked and mounted separately.
- Subtle outline around the path bar.
- Fixed: the counters at the bottom right no longer count section headings.

## 1.0.14 – 2026-12-31

### Deutsch
- Behoben: Export und Import der Einstellungen stehen wieder sauber unter der Beschreibung.

### English
- Fixed: the settings export and import buttons sit properly below their description.

## 1.0.13 – 2026-12-31

### Deutsch
- **Einstellungen exportieren und importieren**, einschließlich Seitenleiste, Tabs, Tastenkürzel und Servern. Passwörter, Tokens und private Schlüssel sind nicht enthalten.
- Die Info-Seite unterscheidet Fork und Originalprojekt, Fehlermeldungen gehen an den Fork.

### English
- **Export and import settings**, including sidebar, tabs, shortcuts and servers. Passwords, tokens and private keys are not included.
- The About page tells the fork and the original project apart; bug reports go to the fork.

## 1.0.12 – 2026-12-31

Erste Veröffentlichung des Forks. Basis ist Orbit 1.0.11.
First release of the fork, based on Orbit 1.0.11.

### Deutsch

**Neu in diesem Release**
- Dateivorgänge mit Verlauf und Kopiergeschwindigkeit.
- Ordnervergleich in der geteilten Ansicht.
- Suchfilter für Dateiendung, Größe und Änderungsdatum.
- Eisgraues Orbit-Icon, Update-Suche im Fork.

**Seit Orbit 1.0.11 hinzugekommen**
- **Deutsche Oberfläche**, umschaltbar in den Einstellungen.
- **Sortieren und Gruppieren wie in Dolphin**, Ordner zuerst.
- **Zoom in allen Ansichten** per Regler und Strg+Mausrad.
- **Info-Leiste** (F11) mit Vorschau, Bild- und Mediendaten und Ordnergröße.
- **Drehbare 3D-Vorschau** für STEP, STL und 3MF, dazu Miniaturbilder. STEP braucht OpenCascade 7.9.
- **Musik-Player** für Audiodateien direkt in Orbit (über `mpv`), Albumcover als Miniaturbild.
- **Rückgängig** (Strg+Z) für Verschieben, Umbenennen und Papierkorb, auch über Laufwerke hinweg.
- **Mehrere Dateien umbenennen** mit Muster, Suchen und Ersetzen und Vorschau.
- **Drag & Drop:** Auswahl zwischen Kopieren, Verschieben und Verknüpfen; Ordner öffnen sich beim Verweilen.
- **Suche „Ab hier“** im aktuellen Ordner, auch in Cloud-Ordnern.
- **Detailspalten** für Berechtigungen und Besitzer, Breiten werden gemerkt.
- **Anpassbare Seitenleiste:** eigene Bereiche, Reihenfolge, Schriftgröße, Zeilenhöhe.
- **KDE-Aktionen im Kontextmenü**, Warnfarben bei vollen Laufwerken.
- **Neues Fenster** mit Strg+N.
- **Orbit als Standard-Dateimanager und Dateidialog** für Browser und andere Apps, per Schalter in den Einstellungen.
- **SMB-Anmeldungen** werden im Schlüsselbund gespeichert.
- **Natives Wayland** mit X11 als Ausweichlösung.
- Behoben: Die Entfernen-Taste löscht alle markierten Elemente.

### English

**New in this release**
- File operations with history and copy speed.
- Folder comparison in split view.
- Search filters for file extension, size and modification date.
- Ice-grey Orbit icon, update check against the fork.

**Added since Orbit 1.0.11**
- **German interface**, switchable in Settings.
- **Sorting and grouping like Dolphin**, folders first.
- **Zoom in every view** with a slider and Ctrl+wheel.
- **Info panel** (F11) with preview, picture and media details and folder size.
- **Rotatable 3D preview** for STEP, STL and 3MF, plus thumbnails. STEP needs OpenCascade 7.9.
- **Music player** for audio files right in Orbit (through `mpv`), album art as thumbnails.
- **Undo** (Ctrl+Z) for move, rename and Trash, across drives too.
- **Batch rename** with patterns, search and replace and a preview.
- **Drag and drop:** choose between copy, move and link; folders open while you hover.
- **"Search from here"** in the current folder, in cloud folders too.
- **Details columns** for permissions and owner; widths are remembered.
- **Adjustable sidebar:** own sections, order, font size, row height.
- **KDE actions in the context menu**, warning colours for full drives.
- **New window** with Ctrl+N.
- **Orbit as default file manager and file dialog** for browsers and other apps, with one switch in Settings.
- **SMB logins** are kept in the keyring.
- **Native Wayland** with X11 as a fallback.
- Fixed: the Delete key removes all selected items.

## 1.0.0 – 1.0.11

Diese Versionen stammen vom Originalprojekt von danny19862025.
These versions come from the original project by danny19862025.

| Version | Datum / Date | Deutsch | English |
|---|---|---|---|
| [1.0.11](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.11) | 2026-12-30 | Umbenennen unter Windows repariert | Renaming fixed on Windows |
| [1.0.10](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.10) | 2026-12-30 | Mehrere Dateien in der Dropzone auswählen und ziehen | Select and drag several Dropzone files |
| [1.0.9](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.9) | 2026-12-30 | Linux: „Ersetzen oder überspringen“ wird nicht mehr verdeckt | Linux: "Replace or skip" is no longer covered |
| [1.0.8](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.8) | 2026-12-28 | Linux: nicht eingehängte interne Laufwerke sichtbar | Linux: unmounted internal drives are listed |
| [1.0.7](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.7) | 2026-12-28 | Linux: USB-Laufwerke erscheinen von selbst | Linux: USB drives appear by themselves |
| [1.0.6](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.6) | 2026-12-23 | Pfad einfügen und öffnen, Terminal-Knopf | Paste and go, terminal button |
| [1.0.4](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.4) | 2026-12-05 | Papierkorb leeren unter Windows repariert | Emptying the Recycle Bin fixed on Windows |
| [1.0.3](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.3) | 2026-11-28 | SSH-Verbindungen unter Windows repariert | SSH connections fixed on Windows |
| [1.0.2](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.2) | 2026-11-28 | Sparsamerer Suchindex unter Windows | Lighter search index on Windows |
| [1.0.1](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.1) | 2026-11-28 | Eigenes Eigenschaften-Fenster für Laufwerke | Themed Properties for drives |
| [1.0.0](https://github.com/danny19862025/orbit-file-manager/releases/tag/v1.0.0) | 2026-11-26 | Erste Veröffentlichung | First release |
