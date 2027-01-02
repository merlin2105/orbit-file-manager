# Änderungen / Changelog

Alle Neuerungen dieses Forks ([merlin2105/orbit-file-manager](https://github.com/merlin2105/orbit-file-manager)), neueste zuerst. Sie betreffen die Linux-Version.
Everything new in this fork, newest first. The changes are in the Linux version. Downloads: [Releases](https://github.com/merlin2105/orbit-file-manager/releases).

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
