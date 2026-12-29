# Editor Tools

Sammlung von Hilfstools für den Unity-Editor.

## Voraussetzungen

- Unity 2021.3 oder neuer
- Git ist installiert und im Suchpfad

## Installation

Unity → *Window → Package Manager → + → Add package from git URL*:

    https://github.com/slamander-productions/unity-tools.git?path=/editor-tools#main

## Nutzung

### Replace Component

Rechtsklick auf eine Komponente → *Replace Component...*

Tauscht das Script einer Komponente im Prefab bzw. in der Szene aus. Felder mit gleichem Namen und
Referenzen auf die Komponente bleiben erhalten. Vorher wird ein Backup unter
`Library/ReplaceComponentBackups` angelegt.

Hat das Projekt schon eine eigene Kopie von `ReplaceComponent.cs`, diese löschen, sonst ist der
Menüpunkt doppelt.

## Update

Beim Start des Editors wird höchstens einmal am Tag geprüft, ob auf `main` eine neuere Version liegt.
Installiert wird erst nach Zustimmung.

- *Tools → Editor Tools → Nach Updates suchen*
- *Tools → Editor Tools → Beim Start nach Updates suchen* (an/aus)
- Von Hand: dieselbe Git-URL noch einmal hinzufügen

## Deinstallation

*Package Manager → Editor Tools → Remove*

## Versionierung

`MAJOR.MIGRATION.PATCH`, die Version steht in [package.json](package.json).

## Neues Tool in dieses Paket aufnehmen

Eigenen Ordner unter `Editor/` anlegen, Namespace `SlamanderProductions.EditorTools`, Menüpunkte unter
`Tools/Editor Tools/`. `.meta`-Dateien mit committen.

## Lizenz

[MIT](LICENSE.md)
