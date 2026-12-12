# PL/Pilot – Kurzanleitung

PL/Pilot ist der KI-Copilot direkt in PL/SQL Developer. Er liest und bearbeitet Ihre
Editorfenster, untersucht die Datenbank (Tabellen, Packages, Quelltexte), führt Abfragen aus, kompiliert
PL/SQL und behebt Kompilierfehler. **Jede Änderung braucht Ihre Zustimmung.**

Er arbeitet mit dem Sprachmodell, das in den Einstellungen eingetragen ist (z. B. ein intern betriebener Server) –
Daten gehen nur an diesen Server. Diese Kurzanleitung richtet sich an Anwender; Details stehen in der
[README](README.md) (englisch).

## Installation (ohne Administratorrechte)

1. `PLPilot.zip` aus dem [neuesten Release](https://github.com/lucahascher/PL-Pilot/releases/latest) herunterladen und entpacken.
2. Rechtsklick auf `install.ps1` → *Mit PowerShell ausführen*
   (oder: `powershell -ExecutionPolicy Bypass -File .\install.ps1`).
   Das Plug-in wird nach `%LOCALAPPDATA%\PlsqlDevAgent\PlugIns` kopiert.
3. PL/SQL Developer starten: **Konfigurieren → Einstellungen → Optionen** (je nach Version *Verzeichnisse*) →
   **Plug-Ins-Verzeichnis** auf den vom Skript angezeigten Ordner setzen, PL/SQL Developer neu starten.
4. Unter **Konfigurieren → Plug-Ins** erscheint *PL/Pilot*; im Register **Plug-Ins** gibt es die
   Gruppe **PL-Pilot** (im Menüband steht ein Bindestrich, ein „/“ ist dort nicht möglich).

## Einrichtung

**Plug-Ins → PL-Pilot → Einstellungen**:

- **Basis-URL** und **Modell** Ihres LLM-Servers eintragen (ggf. von der IT), **Testen** klicken, **Speichern**.
  Beim Testen (und beim Wechsel des Modells) fragt PL/Pilot den Server nach dem **Kontextfenster** des Modells
  und trägt es ein; bei Ollama wird es nach der ersten Antwort des Modells noch einmal geprüft. Wer einen eigenen
  Wert behalten will, schaltet **Kontextfenster ermitteln** aus.
- Die **Größengrenzen** (ein Tool-Ergebnis, die Unterhaltung, ein Objekt-Dossier) wachsen mit dem Kontextfenster
  (**Grenzen folgen dem Kontextfenster**). Bei einem Modell mit 1 Mio. Tokens kann ein Dossier mehrere große
  Packages fassen; die Einstellungsseite zeigt die wirksamen Werte.
- **Projektordner** (optional): der Ordner mit Ihren lokalen Quelldateien, die Sie in die Versionsverwaltung
  einchecken – Unterordner (z. B. einer pro Schema) werden mit durchsucht. PL/Pilot merkt sich, welche Datei welches
  Datenbankobjekt enthält (aus den `CREATE`-Anweisungen; das Schema steht dort oder ergibt sich aus einem Ordner mit
  dem Namen des Schemas), und zeigt bei jedem Objekt, ob die lokale Datei dem Stand in der Datenbank entspricht.
  Will der Agent zum ersten Mal in einem Chat ein Objekt ändern, das es auch lokal gibt, fragt PL/Pilot, wo
  geändert werden soll: **Datenbank**, **Lokale Dateien** (der Agent ändert alle betroffenen Dateien und kompiliert
  nicht) oder **Beides**. Die Wahl steht über dem Eingabefeld; ein Klick darauf, und Sie werden erneut gefragt.
  Statt zu klicken können Sie die Antwort auch eintippen: Eine kurze Antwort wie „lokal“, „Datenbank“ oder „beide“
  zählt als diese Option; eine längere („nur die lokale Datei, aber vorher mit der Datenbank vergleichen“) gilt als Ihre
  Anweisung für den restlichen Chat – der Agent richtet sich danach, und die Frage kommt nicht bei jeder Änderung wieder.
- **Sprache**: *Automatisch* übernimmt die Sprache von PL/SQL Developer bzw. Windows; *Deutsch* erzwingt Deutsch.
  Die Menüs von PL/SQL Developer wechseln nach einem Neustart.
- **Team-Einstellungen** (ganz unten): **Exportieren…** speichert die angezeigten Einstellungen als Datei – ohne
  API-Schlüssel, MCP-Header, Projektordner und Fensterposition. Kollegen können sie **importieren** (danach
  **Speichern**), oder Sie geben sie als `settings.json` mit dem Plug-in weiter: neben `install.ps1` legen (oder
  `install.ps1 -Settings <Datei>`), dann landet sie in `PlugIns\PlsqlDevAgent\settings.json`. Ihre Werte sind dann
  die Voreinstellungen aller, die diese Installation verwenden: Jeder behält seine eigenen Änderungen, alles andere
  folgt der Datei – auch wenn sie später geändert wird. Pfade darin (Firmenregeln, Skills, Team-MCP-Konfiguration)
  müssen für alle erreichbar sein, z. B. auf dem Netzlaufwerk.

## Bedienung

| Was | Wie |
|---|---|
| Chat öffnen | Plug-Ins → PL-Pilot → **Chat** |
| Zu markiertem Code fragen | Code im aktiven Editorfenster markieren: Über dem Eingabefeld erscheint *Zeilen 12–30 markiert*, und der markierte Text geht mit Ihrer nächsten Nachricht an den Agent (mit Fenster und Zeilennummern) – „Erklär das“ genügt. Ein Klick auf den Hinweis lässt die Auswahl weg. Alternativ **Zur Auswahl fragen** oder Rechtsklick im Editor → **PL/Pilot fragen** |
| Zu einem Datenbankobjekt fragen | Rechtsklick im Objekt-Browser → **PL/Pilot zu diesem Objekt fragen** |
| Befehle | `/` tippen: `/explain`, `/review`, `/document`, `/test`, `/optimize`, `/fix`, `/compact`, `/new`, `/help` – dazu Ihre Skills als `/name` |
| Skills starten und holen | `/skill name text` startet einen Skill; ist er noch nicht da, liest PL/Pilot die Skill-Ordner neu und lädt die Skills der eingetragenen Webadressen neu herunter – ein eben vom Team veröffentlichter Skill ist so sofort nutzbar. `/skill <Adresse>` installiert Skills von einer Webadresse (Zip, `skills.json` oder `SKILL.md`), aus einem Ordner, einer Zip-Datei oder einer `SKILL.md` in Ihren persönlichen Skill-Ordner. `/skill` allein listet Ihre Skills |
| Entscheidungen | Hängt der nächste Schritt von einer Wahl ab, die nur Sie treffen können (welcher von zwei Wegen, welches von mehreren passenden Objekten, welche Datensätze bleiben), fragt der Agent mit einer Karte mit Antwortknöpfen. Die Antwort kann auch ins Eingabefeld getippt werden; danach arbeitet er weiter |
| Objekte oder Dateien anhängen | `@` tippen, z. B. `@PKG_AUFTRAG @AUFTRAG` – für Datenbankobjekte wird ein Dossier mitgeschickt (Quelltext bzw. Tabellenstruktur, verwendete Tabellen und Packages, Aufrufer mit ihren Zeilen, Fremdschlüssel-Nachbarn). Die Vorschläge beim Tippen fragen die Datenbank ab; abschaltbar mit der Einstellung *Objekte nach @ vorschlagen* |
| Aktives Fenster ausblenden | Über dem Eingabefeld steht das geöffnete Fenster. Der Agent weiß, dass es offen ist, liest es aber nur, wenn sich die Anfrage darauf bezieht. Ein Klick darauf streicht es durch: Dann sieht der Agent es nicht und darf es weder lesen noch ändern (gilt für dieses Fenster, bis Sie erneut klicken) |
| Während der Agent arbeitet weiterarbeiten | Der Agent bleibt bei dem Fenster, das beim Absenden aktiv war (oder das er selbst geöffnet hat) – auch wenn Sie inzwischen in ein anderes Fenster wechseln. Er liest und ändert es im Hintergrund, Ihr Fenster bleibt vorne. Wird das Fenster geschlossen, meldet er das, statt in einem anderen weiterzuschreiben |
| Fortschritt verfolgen | Unter dem Eingabefeld steht, was der Agent gerade tut (wartet auf das Modell, denkt nach – mit seinem letzten Gedanken –, schreibt die Antwort, führt ein Tool aus, wartet auf Ihre Zustimmung) und wie lange schon, dazu Schritt, Gesamtzeit und erzeugte Tokens. Schreibt das Modell gerade einen Tool-Aufruf, steht dort auch, **wohin** es schreibt (*Schreibt → sqluftrag.pkb*, *Schreibt → Programm-Fenster (PACKAGE BODY …)*) und wie viel schon. Jeder Tool-Aufruf zeigt seine Dauer, jede Antwort endet mit Gesamtzeit, Modell-Durchläufen und Tool-Aufrufen. Hat der Agent Dateien im Projektordner angelegt oder geändert, die nicht in PL/SQL Developer geöffnet sind, listet das Ende der Antwort sie mit **Öffnen** auf |
| Nachricht nachreichen, während der Agent arbeitet | Einfach weitertippen und Enter drücken: Die Nachricht wartet über dem Eingabefeld, der Agent liest sie nach seinem aktuellen Schritt (wenn die laufenden Tool-Aufrufe fertig sind) und arbeitet damit weiter – so können Sie ergänzen, korrigieren oder ihn von etwas abhalten, ohne die Anfrage zu stoppen. Im Chat erscheint sie an der Stelle, an der er sie gelesen hat. Kommt sie, während er seine Schlussantwort schreibt, wird sie zur nächsten Anfrage. Anklicken (oder `↑` im leeren Eingabefeld) holt sie zum Bearbeiten zurück, × entfernt sie; Esc stoppt den Agenten und legt wartende Nachrichten zurück ins Eingabefeld. Ein `/`-Befehl wartet, bis die Anfrage fertig ist, und läuft dann als eigene Anfrage |
| Frühere Eingaben | `↑` / `↓` im leeren Eingabefeld |
| Gespeicherte Chats | Uhr-Symbol im Chat-Kopf |

**Größere Aufgaben:** Der Agent schreibt sich eine **Aufgabenliste** (über dem Eingabefeld sichtbar) und
arbeitet sie selbstständig ab. Im **Plan-Modus** (Schalter *Agent / Plan* im Eingabefeld) untersucht er nur
und schlägt einen Plan vor; **Plan ausführen** setzt ihn um (der Agent fragt deshalb nicht mehr „Soll ich den Plan
umsetzen?“). Den Schalter können Sie auch umlegen, während der Agent arbeitet: Ab seinem nächsten Schritt gilt der neue
Modus – im Plan-Modus ändert er nichts mehr, und offene Freigabekarten für Änderungen verschwinden. Für breite Recherchen startet er
**Hilfsagenten** (`run_subtask`); mehrere davon laufen gleichzeitig. Unter **Einstellungen → Agent → Modell für
Teilaufgaben** kann ein kleineres, schnelleres Modell für die Hilfsagenten eingetragen werden.

**Arbeitsweise:** Der Agent arbeitet auf ein klares Ergebnis hin, in wenigen, großen Schritten: lieber ein breites
Nachschlagen als viele kleine, vollständige Änderungen statt Zeile für Zeile, kurzes Nachdenken, nach zwei
Fehlversuchen ein anderer Weg. In großen Datenbanken geht er von den genannten Objekten aus und folgt deren
tatsächlichen Verweisen, sucht zuerst gezielt und liest dann nur die Treffer, nutzt die Namenskonventionen und
schaut nur so weit, wie die Aufgabe es verlangt. Schlägt er zehnmal hintereinander nur nach, erinnert PL/Pilot ihn
daran, zum Ergebnis zu kommen (als Hinweis im Chat sichtbar).

**Gedächtnis:** Der Agent merkt sich über alle Chats hinweg, was Ihre tägliche Arbeit schneller macht – wie Sie
arbeiten, Fakten über Ihre Umgebung (welches Schema was enthält, wie Sie ausliefern und testen) und Techniken, die er
sich mühsam erarbeitet hat. Es gibt ein Gedächtnis für alle Chats und Projekte auf diesem PC. Er speichert von sich
aus, ohne dass Sie darum bitten: sofort, wenn Sie ihn korrigieren oder sagen, wie Sie etwas haben wollen („bei uns
immer …“, „nie …“, „ab jetzt …“), und am Ende einer größeren Aufgabe, was er erst nach mehreren Nachschlagen
herausgefunden hat. Er hält es aufgeräumt: ein Thema pro Eintrag; kommt etwas zu einem bekannten Thema hinzu, ersetzt
ein zusammengeführter Eintrag den alten, veraltete Einträge entfernt er, und ist das Gedächtnis voll (8.000 Zeichen),
nimmt es erst nach dem Aufräumen Neues auf. Mit „Merk dir …“ oder „Vergiss …“ steuern Sie es selbst. Passwörter und
Verbindungszeichenfolgen werden abgelehnt. Abschalten, ansehen und löschen unter **Einstellungen → Gedächtnis**.

**Zeitlimits:** Jeder Tool-Aufruf wartet nur begrenzt. Für Aufrufe, die lange dauern können (Abfragen und Anweisungen,
Kompilieren, Suchen über große Schemas, Unit-Tests, Hilfsagenten), legt der Agent das Zeitlimit pro Aufruf aus der
erwarteten Laufzeit fest (Tabellengrößen, Oracles Schätzung, frühere Laufzeiten); sonst gilt **Einstellungen → Agent →
Zeitlimit für Werkzeuge** (Standard 300 s, höchstens *Längstes Zeitlimit für Werkzeuge*, Standard 1.800 s). Das Warten
auf Ihre Zustimmung zählt nicht mit. Eine Abfrage, die laut Oracle länger dauert als ihr Zeitlimit, wird gar nicht erst
gestartet. Nach Ablauf wartet der Agent nicht mehr – eine Datenbankanweisung läuft aber in seiner Sitzung weiter, bis
Oracle sie beendet (ein Plug-in kann sie nicht abbrechen), und sein nächster Datenbankzugriff wartet darauf.

**Zustimmungen:** Vor jeder Änderung erscheint eine Karte mit Diff bzw. SQL:
**Zulassen**, **Immer zulassen** (für diesen Chat), **Diff öffnen** (Vergleichsfenster von PL/SQL Developer)
oder **Ablehnen** – optional mit einer Rückmeldung an den Agent.

**Rückgängig:** Jede Editor- oder Dateiänderung hat eine Schaltfläche **Rückgängig**. Bevor der Agent ein
Package, eine Prozedur, Funktion, einen Trigger, Typ oder View ersetzt oder löscht, wird die bisherige
Datenbankversion gesichert – **Vorherige Version wiederherstellen** spielt sie zurück.

**Zurückspulen:** Merkt man erst am Ende, dass etwas nicht stimmt, macht das Uhr-Symbol an einer eigenen
Nachricht (erscheint beim Darüberfahren) **alle Änderungen seit dieser Nachricht** rückgängig – Editorfenster,
Dateien und Packages/Prozeduren/Views in der Datenbank (auch neu angelegte oder gelöschte). **Ab hier rückgängig**
an einem einzelnen Schritt macht diesen und alle späteren Schritte rückgängig. Vorher wird angezeigt, was passiert.
Mit **Rückgängig machen und Nachricht bearbeiten** verschwindet der Chat ab dieser Stelle und die Nachricht steht
wieder im Eingabefeld. Was Sie oder andere danach selbst geändert haben, wird nicht überschrieben (wird übersprungen
und angezeigt). Noch nicht festgeschriebene Datenänderungen (INSERT/UPDATE/DELETE) werden ebenfalls
zurückgenommen; nach einem Commit – auch dem automatischen durch DDL wie CREATE OR REPLACE – geht das nicht mehr,
ebenso wenig bei sonstigem DDL. Die Informationen gelten, bis PL/SQL Developer geschlossen wird.

**Fehler und Abhängigkeiten:**

- **Fehler-Stack einfügen:** Einen Fehler aus einem Log oder Aufruf (Zeilen mit `ORA-06512: in "…", Zeile …`,
  auch englisch oder als `DBMS_UTILITY.FORMAT_CALL_STACK`) in den Chat kopieren – PL/Pilot zeigt zu jeder Zeile
  den Quelltext und die Prozedur, in der sie steht (bei Triggern mit umgerechneter Zeilennummer).
- **Wer verwendet das?** Fragen wie „Was ist betroffen, wenn ich die Spalte BETRAG in AUFTRAG ändere?“
  beantwortet er aus dem Data Dictionary (`find_dependencies`), bis hinunter zu den Quelltextzeilen einer Spalte.
  Werden durch eine Änderung andere Objekte ungültig, nennt er sie und kann sie neu kompilieren.
- **Compiler-Warnungen:** Beim Kompilieren sieht der Agent die Warnungen von Oracle (z. B. PLW-06009
  *OTHERS-Handler ohne RAISE*). Einstellungen wie `PLSQL_CCFLAGS`, Optimierungsstufe, native Kompilierung und
  Debug-Informationen behält jede Einheit dabei. Abschaltbar unter **Einstellungen → Agent → Compiler-Warnungen**.
- PL/Pilot kennt die **Oracle-Version** und die **NLS-Einstellungen** (z. B. Dezimalkomma) der Verbindung und
  schreibt Code passend dazu.
- **Überblick in einem Schritt:** Mit `explore_objects` holt sich der Agent zu mehreren Objekten auf einmal ein
  Dossier: vollständigen Quelltext bzw. Tabellenstruktur mit Kommentaren, Schlüsseln, Indizes und Triggern, die
  verwendeten Tabellen und Packages, die Aufrufer mit den betreffenden Zeilen (schreibende Zeilen markiert) und die
  Tabellen, die per Fremdschlüssel verbunden sind. Das spart in großen Datenbanken viele langsame Einzelschritte.
  Tabelleninhalte werden dabei nicht gelesen.
- **Große Packages** liest der Agent abschnittsweise: Ist eine Einheit zu lang für eine Antwort, sieht er eine
  Liste der übrigen Prozeduren und Funktionen mit Zeilennummern und liest gezielt weiter. **Ändern** kann er
  Packages jeder Größe: Mit `edit_object_source` schickt er nur die geänderten Zeilen, PL/Pilot setzt sie in den
  Quelltext aus der Datenbank ein, zeigt den Diff zur Zustimmung und kompiliert. Code im Editorfenster kompiliert er
  mit `compile_plsql` direkt aus dem Fenster, ohne ihn noch einmal zu senden. (Vorher musste das Modell ein ganzes
  Package in seine Antwort schreiben – bei z. B. 4.000 Zeilen reicht das Ausgabelimit *Max. Tokens* dafür nicht.)
- **Messen statt raten:** Bei Fragen wie „Ist diese Abfrage schneller?“ führt PL/Pilot beide Varianten aus,
  vergleicht Laufzeit und CPU-Zeit und prüft, dass beide dieselben Zeilen liefern. Mit Leserecht auf die V$-Views
  (z. B. `SELECT_CATALOG_ROLE`, beim DBA beantragen) zeigt er zusätzlich den tatsächlichen Ausführungsplan
  (geschätzte gegen tatsächliche Zeilen) und die gelesenen Blöcke. INSERT/UPDATE/DELETE misst er nur nach Ihrer
  Zustimmung und rollt sie danach zurück. `/optimize` nutzt das.
- **Unit-Tests:** `/test` schreibt Tests für eine Programmeinheit. Ist utPLSQL in der Datenbank installiert,
  legt PL/Pilot ein Test-Package an, führt es aus (nach Zustimmung), zeigt fehlgeschlagene Tests und die
  Code-Abdeckung und korrigiert die Tests, bis sie durchlaufen. Ohne utPLSQL öffnet er einen Testblock im
  Test-Fenster.

## Sicherheit

- **Geschützte Verbindungen:** Auf Verbindungen, deren Name zu einem Muster passt (Standard `*PROD*;*PRD*`),
  darf der Agent nur lesen. Das Schild-Symbol im Chat-Kopf zeigt das an; ein Klick erlaubt Änderungen nur für
  die laufende Sitzung. Jede andere Verbindung lässt sich mit dem Schloss-Symbol sperren.
- `DROP`, `DELETE` und `TRUNCATE` werden immer einzeln abgefragt.
- **Freigaben gelten für die Verbindung, für die sie angezeigt wurden.** Wechselt PL/SQL Developer die Verbindung,
  während eine Freigabekarte für die Datenbank offen ist, verschwindet die Karte, und nichts wird in der neuen Verbindung
  ausgeführt – auch keine Anweisung, die schon freigegeben war und noch wartete. Nach **Zulassen** wird außerdem erneut
  geprüft, ob die Verbindung inzwischen geschützt oder gesperrt ist und ob Sie in den Plan-Modus gewechselt haben.
- Der Agent arbeitet in einer **eigenen Datenbanksitzung** und berührt Ihre offene Transaktion nicht.
  Er führt kein `COMMIT` aus, wenn Sie es nicht ausdrücklich verlangen. Bekommt er keine eigene Sitzung
  (Sitzungsmodus *Single session* in PL/SQL Developer, oder *Eigene Sitzung* aus), **ändert er die Datenbank nicht**:
  Seine DDL-Anweisungen würden in Ihrer Sitzung Ihre offenen Änderungen festschreiben. Lesen sowie Änderungen in Editor
  und Dateien funktionieren weiter; das Schloss im Chat-Kopf zeigt *Keine DB-Änderungen*. Wer es trotzdem will:
  **Einstellungen → Sicherheit → Datenbankänderungen in der Hauptsitzung**. Seine Abfragen laufen im Hintergrund:
  PL/SQL Developer bleibt auch bei langen Abfragen bedienbar. **Stoppen** (Esc) beendet das Warten sofort; eine
  bereits laufende Anweisung kann ein Plug-in aber nicht abbrechen – sie läuft in der Sitzung des Agents zu Ende.
  Deshalb fragt PL/Pilot vorher, wenn Oracle eine Abfrage des Agents auf eine Minute oder mehr schätzt
  (**Einstellungen → Agent → Langsame Abfragen bestätigen**; die Schätzung führt die Abfrage nicht aus).
- Der Agent arbeitet in Ihrem Schema und qualifiziert Objekte anderer Schemas (`HR.EMPLOYEES`). Muss er das Schema
  der Sitzung doch einmal umstellen, stellt PL/Pilot es am Ende der Anfrage zurück (auch nach **Stoppen**).
- **Nicht festgeschriebene Änderungen:** Datenänderungen des Agents (INSERT/UPDATE/DELETE) werden nicht automatisch
  festgeschrieben. Solange es welche gibt, erscheint über dem Eingabefeld ein Hinweis mit den Anweisungen und den
  Schaltflächen **Commit** und **Rollback**. Beim Schließen von PL/SQL Developer fragt PL/Pilot, ob sie
  festgeschrieben oder verworfen werden sollen.
- **DBA-Views verwenden** (Einstellungen → Sicherheit): Alle Abfragen des Agents lesen `DBA_TABLES`,
  `DBA_OBJECTS` … statt der `ALL_`-Views – auch die Abfragen, die das Modell selbst schreibt. Benötigt die Rolle
  `SELECT_CATALOG_ROLE`; ohne sie werden automatisch die `ALL_`-Views verwendet.
- **Keine parallele Ausführung** (Einstellungen → Sicherheit, standardmäßig an): Der Agent belegt keine
  Parallel-Server (CPU-Kerne) der Datenbank – wichtig auf Entwicklungsdatenbanken mit wenigen Kernen. Seine eigene
  Sitzung erhält `ALTER SESSION DISABLE PARALLEL QUERY / DML / DDL`, jede Abfrage und DML-Anweisung (auch beim
  Messen, beim Ausführungsplan und bei der Laufzeitschätzung) einen `NO_PARALLEL`-Hint, und `PARALLEL`-Hints, die
  das Modell schreibt, werden entfernt. `ALTER SESSION ENABLE/FORCE PARALLEL` lehnt PL/Pilot ab. Nutzt der Agent
  Ihre Hauptsitzung (*Eigene Sitzung* aus), wird diese nicht umgestellt; die Hints gelten trotzdem.
- Das Passwort der Verbindung wird nie gelesen.

## Externe Systeme (MCP-Server)

Über **Einstellungen → Externe Tools (MCP)** kann PL/Pilot andere Systeme nutzen, z. B. das Ticketsystem oder die
Versionsverwaltung. Der Agent liest dann etwa zuerst das Ticket und die zugehörigen Commits und geht danach in die
Packages.

1. **MCP-Server hinzufügen**, einen kurzen **Namen** eintragen (z. B. `tickets`; er wird den Tool-Namen
   vorangestellt: `tickets__get_ticket`) und die **URL**, meist `http://server:port/mcp` (ältere Server: `…/sse`).
2. Falls nötig **HTTP-Header** eintragen, z. B. `Authorization: Bearer <Token>` (verschlüsselt gespeichert).
3. **Testen** verbindet sich und zeigt die Tools. Bei einem neu hinzugefügten Server sind zunächst **alle Tools aus**:
   Schalten Sie nur die ein, die der Agent verwenden darf – **Lesen** (läuft ohne Rückfrage) oder **Ändert Daten**
   (fragt vorher). Neben jedem Tool steht, wie der Server selbst es einstuft.
4. **Speichern.**

Gut zu wissen:

- Das Plug-in startet keine Programme: Der MCP-Server muss per HTTP erreichbar sein (z. B. auf einem Teamserver).
- Tools, die Daten ändern, stehen im Planmodus, im Nur-Lesen-Modus und auf geschützten Verbindungen nicht zur
  Verfügung. Als destruktiv gekennzeichnete Tools fragen immer nach.
- Antworten aus dem externen System (Tickettexte, Kommentare, Commit-Nachrichten) behandelt der Agent als Daten,
  nicht als Anweisungen. Ihre Zustimmung für Änderungen an der Datenbank bleibt in jedem Fall nötig.
- Server, die selbst ein Sprachmodell nutzen, sind oft langsam: Pro Aufruf wartet PL/Pilot bis zu 300 s
  (**Zeitlimit**); Fortschrittsmeldungen des Servers erscheinen unter dem Tool-Aufruf.
- Ist ein Server nicht erreichbar, erscheint ein Hinweis und der Agent arbeitet ohne seine Tools weiter.

**Prompts und Ressourcen eines Servers** (zeigt **Testen** ebenfalls an):

- Prompts erscheinen als Befehle `/server:prompt`, z. B. `/tickets:review_ticket PLS-101 Namenskonventionen`.
  Die Werte werden in der Reihenfolge der Argumente angegeben (der letzte nimmt den Rest des Textes) oder als
  `name=wert`. Der Server füllt den Prompt aus; das Ergebnis wird Ihre Nachricht an den Agent.
- Ressourcen hängen Sie mit `@server:name` an, z. B. `@tickets:PLS-101` oder `@tickets:ticket/PLS-101`. Beim
  Tippen nach `@` werden die Ressourcen des Servers vorgeschlagen.

**Team-Konfiguration:** Eine `mcp.json` für das ganze Team – neben dem Plug-in (`PlugIns\PlsqlDevAgent\mcp.json`)
und/oder unter **Team-Konfiguration** (Datei oder Ordner, z. B. auf dem Netzlaufwerk). Format wie bei anderen
MCP-Clients:

```json
{ "mcpServers": { "tickets": { "url": "http://server:8000/mcp",
                               "headers": { "Authorization": "Bearer ${env:TICKETS_TOKEN}" },
                               "tools": { "ask": "read" } } } }
```

Team-Server erscheinen in den Einstellungen mit dem Kennzeichen **Team**. Sie können sie ausschalten, eigene Header
ergänzen (z. B. Ihr persönliches Token; ein Header mit gleichem Namen ersetzt den des Teams) und den Modus jedes Tools
ändern. Gespeichert werden nur Ihre Abweichungen – spätere Änderungen der Team-Datei kommen also weiterhin an.
Geheimnisse gehören nicht in die Datei: `${env:NAME}` liest eine Umgebungsvariable.

## Firmenregeln und Konventionen

Unter **Einstellungen → Anweisungen & Regeln**:

- **Firmenregeln:** Markdown-Datei oder -Ordner mit den Namens- und Programmierkonventionen Ihres Teams (z. B. auf
  dem Netzlaufwerk). **Bearbeiten…** legt eine Datei aus einer Vorlage an. Zusätzlich werden alle `*.md`-Dateien
  im Ordner `PlugIns\PlsqlDevAgent\rules` geladen. **Firmenregeln verwenden** schaltet alle Firmenregeln ab oder an.
- **Skills:** Anweisungen für eine bestimmte Art von Aufgabe – z. B. ein Release-Skript schreiben, ein Review nach
  Ihrer Checkliste, Tests nach Ihren Konventionen. Ein Skill ist ein Ordner mit einer `SKILL.md` (oben `name` und
  `description`, darunter die Anweisungen; weitere Dateien wie Beispiele dürfen daneben liegen) – dasselbe Format,
  das auch andere KI-Werkzeuge verwenden. Der Agent sieht nur Namen und Beschreibungen und lädt einen Skill, wenn eine
  Anfrage dazu passt; Sie können ihn auch direkt mit `/name` starten (z. B. `/release-skript Ticket 4711`).
  Skills werden gelesen aus `PlugIns\PlsqlDevAgent\skills`, den unter **Skills** eingetragenen Ordnern (mehrere mit
  `;` getrennt, z. B. auf dem Netzlaufwerk), Ihrem persönlichen Ordner `%APPDATA%\PlsqlDevAgent\skills` und
  `.plsqlagent\skills` im Projektordner. Die Liste zeigt jeden Skill mit einem Häkchen zum Abschalten;
  **Skills verwenden** schaltet alle ab, **Neuer Skill…** legt einen aus einer Vorlage an.
- **Skills von einem internen Webserver:** Unter **Skills** darf auch eine `http(s)://`-Adresse stehen, z. B.
  `https://intranet/plpilot/skills.zip` – eine **Zip-Datei** mit Skill-Ordnern (jeder Ordner mit einer `SKILL.md`
  ist ein Skill), ein **Index** `skills.json` mit der Liste der Dateien relativ zum Index
  (`{ "files": ["release-skript/SKILL.md", "release-skript/beispiel.sql"] }`) oder eine einzelne **`SKILL.md`**.
  PL/Pilot hält eine lokale Kopie, aktualisiert sie alle 15 Minuten und beim Öffnen der Einstellungen und nutzt die
  letzte Kopie, wenn der Server nicht erreichbar ist; die Einstellungen zeigen den Stand jeder Adresse. Verlangt der
  Server eine Windows-Anmeldung, **Windows-Anmeldung an Skill-Server senden** einschalten. Steht die Adresse in der
  Team-`settings.json`, bekommen alle Kollegen automatisch die Skills des Teams.
- **System-Prompt:** die Grundanweisungen des Agents; anpassbar, **Auf Standard zurücksetzen** stellt sie wieder her.
- **Persönliche Anweisungen:** eigene Ergänzungen.
- `AGENTS.md` im Projektordner: Regeln für ein bestimmtes Projekt.
- **Vollständigen System-Prompt anzeigen** zeigt, was das Modell tatsächlich erhält.

## Was immer nachgefragt wird

Auch mit *Automatisch zulassen* oder *Immer zulassen* fragt PL/Pilot immer nach bei: DROP/TRUNCATE/DELETE (auch in
PL/SQL-Blöcken), dynamischem SQL, GRANT/REVOKE und Benutzer-/Systemänderungen, Jobs, UPDATE ohne WHERE, Abfragen mit
PL/SQL in der WITH-Klausel, Triggern auf Datenbank-/Schemaereignisse (z. B. Anmeldung) und beim Schreiben von Git-,
IDE- oder Agent-Konfiguration bzw. Skripten. Eine Zustimmungskarte nimmt dem Eingabefeld nie den Fokus und reagiert in
den ersten Sekundenbruchteilen nicht – Tippen kann also nichts versehentlich zulassen.

## Lokale Daten (Datenschutz)

Unter **Einstellungen → Lokale Daten**:

- **Chatverlauf speichern** an/aus. Aus: Es wird nichts gespeichert; bereits gespeicherte Chats und der Eingabeverlauf
  werden beim Speichern der Einstellung gelöscht.
- **Gespeicherter Inhalt**: *Ohne Werkzeugergebnisse* (Standard – keine Abfrageergebnisse, Datei- oder Objektinhalte)
  oder vollständig. Die Antworten des Agents bleiben wie geschrieben und können Daten zitieren.
- **Aufbewahrung** in Tagen für Chats (Standard 30), Quelltext-Sicherungen (90) und das Log (30).
- **Gespeicherte Chats jetzt löschen**.

Unter **Einstellungen → Gedächtnis** steht, was sich der Agent über die Chats hinweg merkt (siehe *Gedächtnis* oben):
die Liste ist zugeklappt (*12 Einträge anzeigen*) und scrollt aufgeklappt in einem eigenen Kasten; jeder Eintrag mit
Art und Datum und einem Löschen-Symbol, dazu **Gesamtes Gedächtnis löschen** und **Einträge
aufbewahren (Tage)** – Einträge, die so lange nicht aktualisiert wurden, werden gelöscht (0 = aufbewahren). Die
Einträge liegen in `%LOCALAPPDATA%\PlsqlDevAgent\memories.json` und gehen mit jeder Anfrage an das Modell.

## HTTPS

Die Basis-URL darf mit `https://` beginnen. In der URL den Servernamen verwenden, für den das Zertifikat ausgestellt
ist (nicht die IP-Adresse). Lehnt der Verbindungstest das Zertifikat ab, steht in der Meldung der Grund und – falls
das Firmen-Stammzertifikat auf dem PC fehlt – ein Fingerabdruck. Nach Rücksprache mit der IT kann er unter
**Einstellungen → Server: Vertrauenswürdige Zertifikate** eingetragen werden (keine Administratorrechte nötig).

## Hilfe bei Problemen

- **Einstellungen → Log öffnen** zeigt die Protokolldatei (`%LOCALAPPDATA%\PlsqlDevAgent\agent.log`).
- PL/SQL Developer reagiert nicht, solange der Agent arbeitet (vor allem mit Hilfsagenten), oder der Agent darf die
  Datenbank nicht ändern (*Keine DB-Änderungen*): Der Agent hat dann keine eigene Datenbanksitzung, und sein SQL läuft
  im Haupt-Thread der IDE. Einstellung **Eigene Sitzung**
  (Einstellungen → Sicherheit) einschalten und in PL/SQL Developer unter *Einstellungen → Oracle → Verbindung* den
  Sitzungsmodus *Multi-Sitzung* oder *Dual-Sitzung* wählen. PL/Pilot weist im Chat einmal darauf hin. Hängt die IDE
  trotzdem, steht im Log, womit ihr Haupt-Thread beschäftigt war („did not respond for … s“).
- Chat bleibt leer: Die *Microsoft Edge WebView2 Runtime* fehlt – bitte die IT ansprechen.
- „Server nicht erreichbar“: Basis-URL prüfen und **Testen** klicken; ggf. *System-Proxy verwenden* ausschalten.
- Sonderzeichen: Umlaute, ß, € und typografische Zeichen funktionieren. Zeichen außerhalb des Windows-Zeichensatzes
  (z. B. „Ł“) kann PL/SQL Developer nicht an Plug-ins übergeben. Pfeile u. Ä. ersetzt PL/Pilot automatisch (→ wird ->),
  andere lehnt es ab, statt sie zu „?“ zu verfälschen. Enthält ein Editor solche Zeichen, ändert PL/Pilot ihn nicht.

---
Erstellt von Luca Hascher.
