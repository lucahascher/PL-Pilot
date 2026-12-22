using System;
using System.Collections.Generic;
using System.Globalization;

namespace PlsqlDevAgent.Util
{
    /// <summary>
    /// Localization of user-visible texts (English keys, German translations). Texts that are sent to the model
    /// (system prompt, tool results) stay in English on purpose: models follow English instructions most reliably.
    /// </summary>
    public static class L
    {
        public static string Lang { get; private set; } = "en";
        public static bool German => Lang == "de";

        /// <summary>setting: "auto", "en" or "de"; ideLanguage: PL/SQL Developer's translation language (may be empty).</summary>
        public static string Resolve(string setting, string ideLanguage)
        {
            setting = (setting ?? "auto").Trim().ToLowerInvariant();
            if (setting == "de" || setting == "en") return setting;
            var ide = (ideLanguage ?? "").ToLowerInvariant();
            if (ide.Contains("german") || ide.Contains("deutsch")) return "de";
            if (ide.Length > 0) return "en";
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";
        }

        public static void Set(string lang) => Lang = lang == "de" ? "de" : "en";

        /// <summary>For numbers in user-visible texts (1,234 / 1.234).</summary>
        public static CultureInfo Culture => CultureInfo.GetCultureInfo(German ? "de-DE" : "en-US");

        /// <summary>Translates (if a German text exists) and formats.</summary>
        public static string T(string english, params object[] args)
        {
            var text = German && De.TryGetValue(english, out var de) ? de : english;
            return args.Length == 0 ? text : string.Format(text, args);
        }

        private static readonly Dictionary<string, string> De = new Dictionary<string, string>
        {
            // agent run
            ["Stopped."] = "Gestoppt.",
            ["The PL/Pilot setting \"Separate session\" is off, so the agent's SQL runs in PL/SQL Developer's main session on its main thread. It reads the database but does not change it, because a DDL statement there would commit your open changes and a rollback would undo them; editor and file edits work as usual. While a statement runs, the IDE does not react. Turn the setting on (Settings, Safety) to let the agent compile and change the database."] =
                "Die PL/Pilot-Einstellung \"Eigene Sitzung\" ist ausgeschaltet. Das SQL des Agents läuft deshalb in der Hauptsitzung von PL/SQL Developer im Haupt-Thread. Der Agent liest die Datenbank, ändert sie aber nicht: Eine DDL-Anweisung würde dort Ihre offenen Änderungen festschreiben und ein Rollback sie verwerfen. Änderungen in Editor und Dateien funktionieren wie gewohnt. Solange eine Anweisung läuft, reagiert die IDE nicht. Damit der Agent kompilieren und die Datenbank ändern kann, die Einstellung einschalten (Einstellungen, Sicherheit).",
            ["PL/Pilot has no database session of its own here (PL/SQL Developer's session mode), so its SQL runs in your main session on PL/SQL Developer's main thread. It reads the database but does not change it, because a DDL statement there would commit your open changes and a rollback would undo them; editor and file edits work as usual. While a statement runs, the IDE does not react. To let the agent compile and change the database, set Preferences > Oracle > Connection > Session mode to \"Multi session\" or \"Dual session\" and keep the PL/Pilot setting \"Separate session\" on."] =
                "PL/Pilot hat hier keine eigene Datenbanksitzung (Sitzungsmodus von PL/SQL Developer). Sein SQL läuft deshalb in Ihrer Hauptsitzung im Haupt-Thread von PL/SQL Developer. Der Agent liest die Datenbank, ändert sie aber nicht: Eine DDL-Anweisung würde dort Ihre offenen Änderungen festschreiben und ein Rollback sie verwerfen. Änderungen in Editor und Dateien funktionieren wie gewohnt. Solange eine Anweisung läuft, reagiert die IDE nicht. Damit der Agent kompilieren und die Datenbank ändern kann, unter Einstellungen > Oracle > Verbindung den Sitzungsmodus auf \"Multi-Sitzung\" oder \"Dual-Sitzung\" stellen und die PL/Pilot-Einstellung \"Eigene Sitzung\" eingeschaltet lassen.",
            ["PL/Pilot works in PL/SQL Developer's main session here (no session of its own) and the setting \"Database changes in the main session\" is on: a DDL statement of the agent (compile, CREATE, ALTER, DROP) also commits your own open changes. Commit or roll back your work before the agent changes the database. While a statement runs, the IDE does not react."] =
                "PL/Pilot arbeitet hier in der Hauptsitzung von PL/SQL Developer (keine eigene Sitzung), und die Einstellung \"Datenbankänderungen in der Hauptsitzung\" ist eingeschaltet: Eine DDL-Anweisung des Agents (Kompilieren, CREATE, ALTER, DROP) schreibt auch Ihre eigenen offenen Änderungen fest. Schreiben Sie Ihre Arbeit fest oder rollen Sie sie zurück, bevor der Agent die Datenbank ändert. Solange eine Anweisung läuft, reagiert die IDE nicht.",
            ["as you said: \"{0}\""] = "wie angegeben: „{0}“",
            ["Plan mode: the agent makes no further changes in this request and finishes with a plan."] =
                "Plan-Modus: Der Agent nimmt in dieser Anfrage keine weiteren Änderungen vor und schließt mit einem Plan ab.",
            ["Agent mode: from its next step the agent may carry out changes (each one needs your approval)."] =
                "Agent-Modus: Ab dem nächsten Schritt darf der Agent Änderungen ausführen (jede braucht Ihre Zustimmung).",
            // security / local data
            ["This statement runs dynamic SQL whose effect cannot be checked beforehand."] = "Diese Anweisung führt dynamisches SQL aus, dessen Wirkung vorher nicht geprüft werden kann.",
            ["This statement changes privileges, users, roles or system settings."] = "Diese Anweisung ändert Berechtigungen, Benutzer, Rollen oder Systemeinstellungen.",
            ["This statement creates or changes jobs that run later."] = "Diese Anweisung legt Jobs an oder ändert Jobs, die später laufen.",
            ["This query contains PL/SQL (WITH FUNCTION) that can change data."] = "Diese Abfrage enthält PL/SQL (WITH FUNCTION), das Daten ändern kann.",
            ["This UPDATE has no WHERE clause and changes every row."] = "Dieses UPDATE hat keine WHERE-Bedingung und ändert jede Zeile.",
            ["This trigger runs automatically on database or schema events (e.g. at every logon)."] = "Dieser Trigger läuft automatisch bei Datenbank- oder Schemaereignissen (z. B. bei jeder Anmeldung).",
            ["This file belongs to the configuration of git, an IDE or the agent (e.g. git hooks run code on the next commit)."] = "Diese Datei gehört zur Konfiguration von Git, einer IDE oder des Agents (z. B. führen Git-Hooks beim nächsten Commit Code aus).",
            ["This file contains instructions for the agent or for git."] = "Diese Datei enthält Anweisungen für den Agent oder für Git.",
            ["This is a script or program file that can run code."] = "Dies ist eine Skript- oder Programmdatei, die Code ausführen kann.",
            ["(not stored on this PC)"] = "(auf diesem PC nicht gespeichert)",
            ["{0} saved chat(s) and the prompt history were deleted."] = "{0} gespeicherte(r) Chat(s) und der Eingabeverlauf wurden gelöscht.",
            ["Chat history is off: saved chats and the prompt history are deleted and nothing is saved any more."] = "Der Chatverlauf ist ausgeschaltet: Gespeicherte Chats und der Eingabeverlauf werden gelöscht, es wird nichts mehr gespeichert.",
            // uncommitted changes of the agent's session
            ["Stop the agent before committing or rolling back."] = "Stoppen Sie den Agent vor Commit oder Rollback.",
            ["The agent uses the main session of PL/SQL Developer: commit or roll back there."] = "Der Agent nutzt die Hauptsitzung von PL/SQL Developer: Commit oder Rollback bitte dort.",
            ["Committed the changes of the agent."] = "Änderungen des Agents festgeschrieben (Commit).",
            ["Rolled back the changes of the agent."] = "Änderungen des Agents verworfen (Rollback).",
            ["The connection changed while the agent session had uncommitted changes ({0}). PL/SQL Developer has closed that session: check whether they were saved."] =
                "Die Verbindung wurde gewechselt, während die Sitzung des Agents nicht festgeschriebene Änderungen hatte ({0}). PL/SQL Developer hat diese Sitzung geschlossen: Bitte prüfen, ob sie gespeichert wurden.",
            ["The database session of PL/Pilot has uncommitted changes:\n\n{0}\n\nCommit them or roll them back before PL/SQL Developer closes?"] =
                "Die Datenbanksitzung von PL/Pilot hat nicht festgeschriebene Änderungen:\n\n{0}\n\nVor dem Schließen von PL/SQL Developer festschreiben (Commit) oder verwerfen (Rollback)?",
            ["Commit"] = "Festschreiben (Commit)",
            ["Roll back"] = "Verwerfen (Rollback)",
            ["Do not close"] = "Nicht schließen",
            ["The model kept repeating the same text and was stopped. Rephrase the request, split it into smaller steps or use a larger model."] =
                "Das Modell hat immer wieder denselben Text wiederholt und wurde gestoppt. Formulieren Sie die Anfrage um, teilen Sie sie in kleinere Schritte oder verwenden Sie ein größeres Modell.",
            // context window detection
            ["Context window for {0} set to {1:N0} tokens (was {2:N0}). Source: {3}."] =
                "Kontextfenster für {0} auf {1:N0} Tokens gesetzt (vorher {2:N0}). Quelle: {3}.",
            ["LM Studio (model loaded)"] = "LM Studio (Modell geladen)",
            ["model list of the server"] = "Modellliste des Servers",
            ["model list of the server (maximum)"] = "Modellliste des Servers (Maximum)",
            ["Ollama, model loaded"] = "Ollama, Modell geladen",
            ["Ollama, num_ctx of the model"] = "Ollama, num_ctx des Modells",
            ["Ollama, model not loaded"] = "Ollama, Modell nicht geladen",
            ["LM Studio, model loaded"] = "LM Studio, Modell geladen",
            ["Ollama sets the size when it loads the model (OLLAMA_CONTEXT_LENGTH or its default); PL/Pilot checks it again after the model's first answer."] =
                "Ollama legt die Größe beim Laden des Modells fest (OLLAMA_CONTEXT_LENGTH oder Standardwert); PL/Pilot prüft sie nach der ersten Antwort des Modells erneut.",
            ["LM Studio sets the size when it loads the model; PL/Pilot checks it again after the model's first answer."] =
                "LM Studio legt die Größe beim Laden des Modells fest; PL/Pilot prüft sie nach der ersten Antwort des Modells erneut.",
            ["Close anyway"] = "Trotzdem schließen",
            ["(open transaction)"] = "(offene Transaktion)",
            ["Roll back the data changes of: {0}"] = "Datenänderungen zurücknehmen: {0}",
            ["the same transaction contains later changes that are not part of this rewind (e.g. from another chat)"] = "dieselbe Transaktion enthält spätere Änderungen, die nicht zurückgespult werden (z. B. aus einem anderen Chat)",
            ["already committed (by a COMMIT or a DDL statement afterwards)"] = "bereits festgeschrieben (durch ein späteres COMMIT oder eine DDL-Anweisung)",
            // HTTPS
            ["The HTTPS certificate of {0} is not accepted: {1}"] = "Das HTTPS-Zertifikat von {0} wird nicht akzeptiert: {1}",
            ["Could not establish a secure (TLS) connection to {0}. The server may require a TLS version or cipher that Windows on this PC does not offer. ({1})"] =
                "Keine sichere (TLS-)Verbindung zu {0} möglich. Der Server verlangt eventuell eine TLS-Version oder Verschlüsselung, die Windows auf diesem PC nicht anbietet. ({1})",
            ["the server sent no certificate"] = "der Server hat kein Zertifikat gesendet",
            ["it is issued for {0}, not for {1}: use that name in the Base URL"] = "es ist für {0} ausgestellt, nicht für {1}: diesen Namen in der Basis-URL verwenden",
            ["it is expired or not yet valid (valid from {0:d} to {1:d})"] = "es ist abgelaufen oder noch nicht gültig (gültig von {0:d} bis {1:d})",
            ["it was revoked"] = "es wurde widerrufen",
            ["Windows on this PC does not trust its issuer \"{0}\" (self-signed, or the company's root certificate is not installed here)"] =
                "Windows vertraut auf diesem PC dem Aussteller „{0}“ nicht (selbst signiert, oder das Stammzertifikat der Firma ist hier nicht installiert)",
            ["After checking with your IT that it is the right certificate, you can trust it on this PC (no admin rights needed) under Settings → Trusted Certificates with one of these thumbprints: {0}"] =
                "Nachdem Sie mit der IT geklärt haben, dass es das richtige Zertifikat ist, können Sie ihm auf diesem PC (ohne Administratorrechte) unter Einstellungen → Vertrauenswürdige Zertifikate mit einem dieser Fingerabdrücke vertrauen: {0}",
            // rewind
            ["Stop the agent before rewinding."] = "Stoppen Sie den Agent, bevor Sie zurückspulen.",
            ["Editor {0}: put the previous text back"] = "Editor {0}: vorherigen Text wiederherstellen",
            ["the editor text was changed afterwards or the window was closed"] = "der Editortext wurde danach geändert oder das Fenster geschlossen",
            ["File {0}: delete (created by the agent)"] = "Datei {0}: löschen (vom Agent angelegt)",
            ["File {0}: restore the previous content"] = "Datei {0}: vorherigen Inhalt wiederherstellen",
            ["the file was changed afterwards"] = "die Datei wurde danach geändert",
            ["{0}: drop (created by the agent)"] = "{0}: löschen (vom Agent angelegt)",
            ["{0}: create again (dropped by the agent)"] = "{0}: wieder anlegen (vom Agent gelöscht)",
            ["{0}: compile the previous version"] = "{0}: vorherige Version kompilieren",
            ["it belongs to connection {0}"] = "gehört zur Verbindung {0}",
            ["the agent is read-only on this connection (unlock it in the chat header)"] = "der Agent darf auf dieser Verbindung nur lesen (im Chat-Kopf entsperren)",
            ["it was changed in the database afterwards"] = "wurde danach in der Datenbank geändert",
            ["not undone: {0}"] = "nicht rückgängig gemacht: {0}",
            ["Not undone (cannot be undone automatically): {0}"] = "Nicht rückgängig gemacht (automatisch nicht möglich): {0}",
            ["Stopped. The last database statement is still running in the agent's session (it cannot be interrupted from a plug-in); the agent's next database access waits until it has finished."] =
                "Gestoppt. Die letzte Datenbankanweisung läuft in der Sitzung des Agenten noch weiter (ein Plug-in kann sie nicht abbrechen); der nächste Datenbankzugriff des Agenten wartet, bis sie fertig ist.",
            ["Reached {0} steps, continuing automatically ({1})."] = "{0} Schritte erreicht, wird automatisch fortgesetzt ({1}).",
            ["Stopped after {0} steps. Send \"continue\" to let the agent go on."] = "Nach {0} Schritten angehalten. Mit „weiter“ arbeitet der Agent weiter.",
            ["{0} open task(s), continuing automatically ({1})."] = "{0} offene Aufgabe(n), wird automatisch fortgesetzt ({1}).",
            ["The model announced a step but did not run it, continuing automatically ({0})."] =
                "Das Modell hat einen Schritt angekündigt, aber nicht ausgeführt – wird automatisch fortgesetzt ({0}).",
            ["The answer was cut off at the answer length limit (Settings, Max Tokens: {0}), continuing automatically ({1})."] =
                "Die Antwort wurde an der Längengrenze abgeschnitten (Einstellungen, Max. Tokens: {0}), wird automatisch fortgesetzt ({1}).",
            ["The model was still thinking when it reached the answer length limit (Settings, Max Tokens: {0}); continuing automatically and asking it to think less ({1})."] =
                "Das Modell hat noch nachgedacht, als es die Längengrenze der Antwort erreicht hat (Einstellungen, Max. Tokens: {0}); es geht automatisch weiter und soll kürzer nachdenken ({1}).",
            ["The answer was cut off at the answer length limit (Settings, Max Tokens: {0}). The model's thinking counts too: raise the limit if your server allows it, or set 0 to let the server decide."] =
                "Die Antwort wurde an der Längengrenze abgeschnitten (Einstellungen, Max. Tokens: {0}). Das Nachdenken des Modells zählt mit: Erhöhen Sie die Grenze, wenn Ihr Server das erlaubt, oder setzen Sie 0, dann entscheidet der Server.",
            ["The model returned an empty answer."] = "Das Modell hat eine leere Antwort geliefert.",
            ["Switched the session back from schema {0} to {1}, the schema you work in."] = "Die Sitzung wurde von Schema {0} zurück auf {1} umgestellt, das Schema, in dem Sie arbeiten.",
            ["Run a slow query? Oracle estimates {0}"] = "Langsame Abfrage ausführen? Oracle schätzt {0}",
            ["about {0}"] = "etwa {0}",
            ["Once it runs, the plug-in cannot stop the statement: the agent's database session stays busy until it finishes."] =
                "Sobald sie läuft, kann das Plug-in die Anweisung nicht abbrechen: Die Datenbanksitzung des Agenten bleibt bis zum Ende belegt.",
            ["Could not switch the session back to schema {0}, the schema you work in: {1}"] ="Die Sitzung konnte nicht zurück auf Schema {0} umgestellt werden, das Schema, in dem Sie arbeiten: {1}",
            ["The agent stopped with {0} open task(s). Send \"continue\" to let it go on."] = "Der Agent hat mit {0} offenen Aufgabe(n) angehalten. Mit „weiter“ arbeitet er weiter.",
            ["Compacting the conversation…"] = "Unterhaltung wird zusammengefasst…",
            // status line before the model's turn
            ["Reading the settings of the external tools (MCP)"] = "Liest die Einstellungen der externen Werkzeuge (MCP)",
            ["Connecting to the external tools (MCP): {0}"] = "Verbindet mit den externen Werkzeugen (MCP): {0}",
            ["Reading the editor and the database connection"] = "Liest den Editor und die Datenbankverbindung",
            ["Reading the database version and settings"] = "Liest Version und Einstellungen der Datenbank",
            ["it first reads the attachments (about {0} tokens)"] = "es liest zuerst die Anhänge (etwa {0} Tokens)",
            ["The model summarizes the earlier conversation"] = "Das Modell fasst die bisherige Unterhaltung zusammen",
            ["Reading {0} from the external tool {1} (MCP)"] = "Liest {0} aus dem externen Werkzeug {1} (MCP)",
            ["Looking up the @-mentioned objects"] = "Sucht die mit @ genannten Objekte",
            ["Reading the @-mentioned objects from the database"] = "Liest die mit @ genannten Objekte aus der Datenbank",
            ["and {0} more"] = "und {0} weitere",
            ["object status"] = "Objektstatus",
            ["synonyms"] = "Synonyme",
            ["references"] = "Referenzen",
            ["objects that use them"] = "Objekte, die sie verwenden",
            ["foreign keys"] = "Fremdschlüssel",
            ["table statistics"] = "Tabellenstatistiken",
            ["source and columns"] = "Quelltext und Spalten",
            ["local files"] = "lokale Dateien",
            ["related tables"] = "verwandte Tabellen",
            ["calling lines"] = "aufrufende Zeilen",
            ["related programs"] = "verwandte Programme",
            ["Nothing to compact yet."] = "Noch nichts zum Zusammenfassen.",
            ["Could not reach {0}: {1}"] = "{0} ist nicht erreichbar: {1}",
            ["The request to {0} timed out."] = "Zeitüberschreitung bei der Anfrage an {0}.",
            ["LLM server returned {0} {1}: {2}"] = "Der LLM-Server meldet {0} {1}: {2}",
            ["Timed out after 20 s."] = "Zeitüberschreitung nach 20 s.",
            // chat window
            ["Please configure the LLM server and model first (Settings)."] = "Bitte zuerst LLM-Server und Modell konfigurieren (Einstellungen).",
            ["Deleted memory entries: {0}."] = "Gelöschte Einträge des Gedächtnisses: {0}.",
            ["The agent asked whether to carry out the change; continuing automatically – the change is shown to you for approval ({0})."] =
                "Der Agent hat gefragt, ob er die Änderung ausführen soll; es geht automatisch weiter – die Änderung wird Ihnen zur Zustimmung angezeigt ({0}).",
            ["replaces {0}"] = "ersetzt {0}",
            ["removes {0}"] = "entfernt {0}",
            ["The request ended before the agent read your queued message(s): they are back in the input box."] =
                "Die Anfrage endete, bevor der Agent Ihre wartende(n) Nachricht(en) gelesen hat: Sie stehen wieder im Eingabefeld.",
            ["The agent is busy."] = "Der Agent ist beschäftigt.",
            ["Nothing to retry."] = "Nichts zum Wiederholen.",
            ["Stop the agent before opening another chat."] = "Bitte den Agent stoppen, bevor ein anderer Chat geöffnet wird.",
            ["Chat not found."] = "Chat nicht gefunden.",
            ["PL/Pilot is working…"] = "PL/Pilot arbeitet…",
            ["PL/Pilot finished."] = "PL/Pilot ist fertig.",
            ["Open an editor window (SQL, Program, Test or Command window) first."] = "Bitte zuerst ein Editorfenster öffnen (SQL-, Programm-, Test- oder Befehlsfenster).",
            ["Replaced the selection in the editor."] = "Auswahl im Editor ersetzt.",
            ["Inserted at line {0} in the editor."] = "In Zeile {0} im Editor eingefügt.",
            ["Select the code to replace in the editor first."] = "Bitte zuerst den zu ersetzenden Code im Editor markieren.",
            ["The selected text could not be located in the editor (block selections are not supported)."] = "Der markierte Text wurde im Editor nicht gefunden (Blockmarkierungen werden nicht unterstützt).",
            ["Undo information is no longer available (it is kept until PL/SQL Developer is closed)."] = "Die Informationen zum Rückgängigmachen sind nicht mehr vorhanden (sie bleiben bis zum Schließen von PL/SQL Developer erhalten).",
            ["Not reverted: the editor content changed after the edit, or a different window is active. Activate the window or use Undo (Ctrl+Z) in the editor."] = "Nicht rückgängig gemacht: Der Editorinhalt wurde danach geändert oder ein anderes Fenster ist aktiv. Bitte das Fenster aktivieren oder im Editor Strg+Z verwenden.",
            ["The file was changed after the edit; not reverted."] = "Die Datei wurde danach geändert; nicht rückgängig gemacht.",
            ["Not reverted: {0}"] = "Nicht rückgängig gemacht: {0}",
            ["Reverted."] = "Rückgängig gemacht.",
            ["Backup not found."] = "Sicherung nicht gefunden.",
            ["Not restored: the agent is read-only on this connection. Unlock the connection in the chat header first."] = "Nicht wiederhergestellt: Der Agent ist auf dieser Verbindung schreibgeschützt. Bitte die Verbindung zuerst im Chat-Kopf entsperren.",
            ["Not restored: the backup belongs to {0}, but PL/SQL Developer is connected to {1}."] = "Nicht wiederhergestellt: Die Sicherung gehört zu {0}, PL/SQL Developer ist aber mit {1} verbunden.",
            ["Restore failed: {0}"] = "Wiederherstellung fehlgeschlagen: {0}",
            ["Base URL must be an http(s) URL, e.g. http://server:8000/v1"] = "Die Basis-URL muss eine http(s)-URL sein, z. B. http://server:8000/v1",
            ["The project folder does not exist."] = "Der Projektordner existiert nicht.",
            ["Extra request JSON is invalid: {0}"] = "Das zusätzliche Anfrage-JSON ist ungültig: {0}",
            ["Project folder for the agent (SQL / PL/SQL files, AGENTS.md)"] = "Projektordner für den Agent (SQL-/PL/SQL-Dateien, AGENTS.md)",
            ["Company rules file (Markdown)"] = "Datei mit Firmenregeln (Markdown)",
            // skills, team settings
            ["Folder with skills (one sub folder with a SKILL.md per skill)"] = "Ordner mit Skills (je Skill ein Unterordner mit einer SKILL.md)",
            ["Not a skill file."] = "Keine Skill-Datei.",
            ["Enter the name of the skill in the header (name: …): lower case letters, digits, - and _."] =
                "Bitte den Namen des Skills im Kopf eintragen (name: …): Kleinbuchstaben, Ziffern, - und _.",
            ["A skill named {0} already exists: {1}"] = "Ein Skill namens {0} existiert bereits: {1}",
            ["Enter a description in the header (description: …): what the skill does and when the agent should use it."] =
                "Bitte im Kopf eine Beschreibung eintragen (description: …): was der Skill tut und wann der Agent ihn verwenden soll.",
            ["{0}: downloaded now"] = "{0}: soeben heruntergeladen",
            ["{0}: copy of {1}"] = "{0}: Kopie vom {1}",
            ["{0}: {1} – using the copy of {2}"] = "{0}: {1} – die Kopie vom {2} wird verwendet",
            ["{0}: {1}"] = "{0}: {1}",
            ["no answer within {0} s"] = "keine Antwort innerhalb von {0} s",
            ["The address is neither a zip file, an index (JSON with \"files\") nor a SKILL.md."] =
                "Die Adresse ist weder eine Zip-Datei noch ein Index (JSON mit \"files\") noch eine SKILL.md.",
            ["The download contains no SKILL.md."] = "Der Download enthält keine SKILL.md.",
            ["access denied (HTTP {0}). If the server needs your Windows login, switch on \"Send Windows login to skill servers\"."] =
                "Zugriff verweigert (HTTP {0}). Wenn der Server Ihre Windows-Anmeldung braucht, „Windows-Anmeldung an Skill-Server senden“ einschalten.",
            ["{0} answered HTTP {1} {2}"] = "{0} antwortete mit HTTP {1} {2}",
            ["the server answered HTTP {0} {1}"] = "der Server antwortete mit HTTP {0} {1}",
            ["{0} is too large (more than {1} MB)."] = "{0} ist zu groß (mehr als {1} MB).",
            ["The index is not valid JSON: {0}"] = "Der Index ist kein gültiges JSON: {0}",
            ["The index has no \"files\" list."] = "Der Index hat keine Liste \"files\".",
            ["The index lists more than {0} files."] = "Der Index nennt mehr als {0} Dateien.",
            ["The zip file contains more than {0} files."] = "Die Zip-Datei enthält mehr als {0} Dateien.",
            ["{0} in the zip file is larger than {1} MB."] = "{0} in der Zip-Datei ist größer als {1} MB.",
            ["The skills are larger than {0} MB in total."] = "Die Skills sind insgesamt größer als {0} MB.",
            ["Refused the path \"{0}\": only relative paths inside the skills are allowed."] =
                "Pfad „{0}“ abgelehnt: Nur relative Pfade innerhalb der Skills sind erlaubt.",
            ["Export settings"] = "Einstellungen exportieren",
            ["Import settings"] = "Einstellungen importieren",
            ["The file is not valid JSON: {0}"] = "Die Datei ist kein gültiges JSON: {0}",
            ["The file does not contain PL/Pilot settings."] = "Die Datei enthält keine PL/Pilot-Einstellungen.",
            ["Could not read {0}: {1}"] = "{0} konnte nicht gelesen werden: {1}",
            ["Could not save {0}: {1}"] = "{0} konnte nicht gespeichert werden: {1}",
            ["PL/Pilot is still working. Close PL/SQL Developer anyway?"] = "PL/Pilot arbeitet noch. PL/SQL Developer trotzdem schließen?",
            ["PL/Pilot is still executing a database statement. Close PL/SQL Developer anyway?"] = "PL/Pilot führt noch eine Datenbankanweisung aus. PL/SQL Developer trotzdem schließen?",
            ["The Microsoft Edge WebView2 Runtime is not installed.\n\nIt is part of current Windows 10/11 installations; ask IT to install the \"Evergreen WebView2 Runtime\"."] =
                "Die Microsoft Edge WebView2 Runtime ist nicht installiert.\n\nSie ist Teil aktueller Windows-10/11-Installationen; bitte die IT, die „Evergreen WebView2 Runtime“ zu installieren.",
            ["Could not start the chat view:\n{0}\n\nSee {1}"] = "Die Chat-Ansicht konnte nicht gestartet werden:\n{0}\n\nSiehe {1}",
            ["Allowed"] = "Zugelassen",
            ["Allowed (always for this chat)"] = "Zugelassen (immer in diesem Chat)",
            ["Allowed automatically (“Always Allow” in this chat)"] = "Automatisch zugelassen („Immer zulassen“ in diesem Chat)",
            ["Allowed automatically (setting “{0}”)"] = "Automatisch zugelassen (Einstellung „{0}“)",
            ["Auto Approve Editor Edits"] = "Editor-Änderungen automatisch zulassen",
            ["Auto Approve SQL"] = "SQL automatisch zulassen",
            ["Auto Approve File Writes"] = "Dateiänderungen automatisch zulassen",
            ["Rejected"] = "Abgelehnt",
            ["Cancelled"] = "Abgebrochen",
            // approvals (titles, warnings, diff captions)
            ["Edit editor text"] = "Editortext ändern",
            ["Replace editor text"] = "Editortext ersetzen",
            ["Current editor text"] = "Aktueller Editortext",
            ["Proposed by agent"] = "Vorschlag des Agents",
            ["Compile into database ({0}): {1}"] = "In die Datenbank kompilieren ({0}): {1}",
            ["Execute in database ({0})"] = "In der Datenbank ausführen ({0})",
            ["This statement drops, truncates or deletes data/objects."] = "Diese Anweisung löscht Daten oder Objekte (DROP/TRUNCATE/DELETE).",
            ["Create file {0}"] = "Datei {0} anlegen",
            ["Modify file {0}"] = "Datei {0} ändern",
            ["{0} (current)"] = "{0} (aktuell)",
            ["{0} (proposed)"] = "{0} (Vorschlag)",
            ["Change in database ({0}): {1}"] = "In der Datenbank ändern ({0}): {1}",
            ["{0} (database)"] = "{0} (Datenbank)",
            ["cut off at the output limit"] = "am Ausgabelimit abgeschnitten",
            ["text of the editor window"] = "Text des Editorfensters",
            ["The model's answer reached the max tokens limit ({0}) in the middle of a tool call. The call was not executed; the model was asked to send smaller steps (Settings, Max tokens)."] =
                "Die Antwort des Modells hat mitten in einem Werkzeugaufruf das Limit Max. Tokens ({0}) erreicht. Der Aufruf wurde nicht ausgeführt; das Modell wurde gebeten, kleinere Schritte zu senden (Einstellungen, Max. Tokens).",
            ["The server returned a tool call as plain text instead of executing it ({0}); it was hidden and the model was asked to repeat it properly."] =
                "Der Server hat einen Werkzeugaufruf als reinen Text geliefert statt ihn auszuführen ({0}); er wurde ausgeblendet und das Modell gebeten, ihn korrekt zu wiederholen.",
            ["Restore {0} from backup {1} ({2})"] = "{0} aus Sicherung {1} wiederherstellen ({2})",
            ["Recompile {0} invalid objects ({1})"] = "{0} ungültige Objekte neu kompilieren ({1})",
            ["Measure in database ({0}), changes are rolled back"] = "In der Datenbank messen ({0}), Änderungen werden zurückgerollt",
            ["The statement is executed and rolled back afterwards. Effects outside the transaction remain, e.g. used sequence values and autonomous transactions in triggers."] =
                "Die Anweisung wird ausgeführt und danach zurückgerollt. Wirkungen außerhalb der Transaktion bleiben, z. B. verbrauchte Sequenzwerte und autonome Transaktionen in Triggern.",
            ["Run unit tests ({0}): {1}"] = "Unit-Tests ausführen ({0}): {1}",
            ["Current database version"] = "Aktuelle Datenbankversion",
            ["Backup {0}"] = "Sicherung {0}",
            ["{0}/{1} done"] = "{0}/{1} erledigt",
            // mentions
            ["not found"] = "nicht gefunden",
            ["{0}, {1} lines"] = "{0}, {1} Zeilen",
            ["{0}, dossier"] = "{0}, Dossier",
            ["The agent has looked things up {0} times in a row without a result: reminded it to focus on the task."] =
                "Der Agent hat {0}-mal hintereinander nachgeschlagen, ohne zu einem Ergebnis zu kommen: Er wurde daran erinnert, sich auf die Aufgabe zu konzentrieren.",
            // database or local files
            ["Database"] = "Datenbank",
            ["Local files only"] = "Nur lokale Dateien",
            ["Local files only (no database changes)"] = "Nur lokale Dateien (keine Datenbankänderungen)",
            ["Both"] = "Beides",
            ["{0} also exists in local files of the project folder ({1}). Where should the agent make changes in this chat?"] =
                "{0} gibt es auch in lokalen Dateien des Projektordners ({1}). Wo soll der Agent in diesem Chat Änderungen vornehmen?",
            // /help
            ["**Commands** (type `/` in the input box):"] = "**Befehle** (im Eingabefeld `/` tippen):",
            ["Own commands: Settings → Custom commands, or `.plsqlagent/commands/<name>.md` in the project folder. Mention objects or files with `@NAME` to attach their source."] =
                "Eigene Befehle: Einstellungen → Eigene Befehle oder `.plsqlagent/commands/<name>.md` im Projektordner. Mit `@NAME` werden Objekte oder Dateien angehängt.",
            ["Explain what the selected code / active editor does"] = "Erklären, was der markierte Code bzw. der aktive Editor macht",
            ["Code review: bugs, performance, security, style"] = "Code-Review: Fehler, Performance, Sicherheit, Stil",
            ["Add header comments / documentation"] = "Kopfkommentare / Dokumentation ergänzen",
            ["Write unit tests for the program unit (utPLSQL if installed)"] = "Unit-Tests für die Programmeinheit schreiben (utPLSQL, falls installiert)",
            ["Analyse and improve performance (measures the statements)"] = "Performance analysieren und verbessern (misst die Anweisungen)",
            ["Compile the active editor and fix all errors"] = "Aktiven Editor kompilieren und alle Fehler beheben",
            ["Start a new chat"] = "Neuen Chat beginnen",
            ["Summarize the conversation to free context"] = "Unterhaltung zusammenfassen, um Kontext freizugeben",
            ["List the available commands"] = "Verfügbare Befehle anzeigen",
            // /skill
            ["Start a skill (pulled from your skill sources if it is not here yet), or install one from an address"] =
                "Skill starten (wird aus Ihren Skill-Quellen geholt, falls er noch nicht da ist) oder von einer Adresse installieren",
            ["Skills are switched off (Settings → Instructions & Rules → Use skills)."] = "Skills sind ausgeschaltet (Einstellungen → Anweisungen & Regeln → Skills verwenden).",
            ["The skill {0} is not here yet: reading the skill folders again and downloading the skills of {1} web address(es)…"] =
                "Der Skill {0} ist noch nicht da: Die Skill-Ordner werden neu gelesen und die Skills von {1} Webadresse(n) neu heruntergeladen …",
            ["The skill {0} is not here yet: reading the skill folders again…"] = "Der Skill {0} ist noch nicht da: Die Skill-Ordner werden neu gelesen …",
            ["Found the skill {0} in {1}."] = "Skill {0} in {1} gefunden.",
            ["The skill {0} is switched off in the settings (Settings → Skills)."] = "Der Skill {0} ist in den Einstellungen ausgeschaltet (Einstellungen → Skills).",
            ["The skill {0} cannot be used: {1}"] = "Der Skill {0} kann nicht verwendet werden: {1}",
            ["There is no skill named {0} in your skill sources (checked again just now)."] = "In Ihren Skill-Quellen gibt es keinen Skill namens {0} (eben neu geprüft).",
            ["Did you mean {0}?"] = "Meinten Sie {0}?",
            ["Available: {0}."] = "Verfügbar: {0}.",
            ["No skills are available yet."] = "Es sind noch keine Skills verfügbar.",
            ["Not reachable: {0}."] = "Nicht erreichbar: {0}.",
            ["To install a skill from a web address, a folder or a zip file: /skill <address>."] =
                "Einen Skill von einer Webadresse, aus einem Ordner oder einer Zip-Datei installieren: /skill <Adresse>.",
            ["Your skills:"] = "Ihre Skills:",
            ["No skills yet."] = "Noch keine Skills.",
            ["`/skill name text` starts a skill – one that is not here yet is pulled from your skill sources first. `/skill address` installs skills from a web address, a folder, a zip file or a SKILL.md into your personal skills folder."] =
                "`/skill name text` startet einen Skill – einer, der noch nicht da ist, wird zuerst aus Ihren Skill-Quellen geholt. `/skill adresse` installiert Skills von einer Webadresse, aus einem Ordner, einer Zip-Datei oder einer SKILL.md in Ihren persönlichen Skill-Ordner.",
            ["Plug-in folder"] = "Plug-in-Ordner",
            ["Skills folder"] = "Skill-Ordner",
            ["Web server"] = "Webserver",
            ["Project folder"] = "Projektordner",
            ["Personal"] = "Persönlich",
            ["Installed into your personal skills folder ({0}):"] = "In Ihren persönlichen Skill-Ordner installiert ({0}):",
            ["updated: the previous version was replaced"] = "aktualisiert: die bisherige Version wurde ersetzt",
            ["Start it with `/name` or `/skill name`."] = "Starten mit `/name` oder `/skill name`.",
            ["Not installed:"] = "Nicht installiert:",
            ["Nothing installed from {0}: {1}"] = "Nichts von {0} installiert: {1}",
            ["Nothing installed from {0}: it contains no SKILL.md."] = "Nichts von {0} installiert: Es enthält keine SKILL.md.",
            ["{0}: a second skill named {1}"] = "{0}: ein zweiter Skill namens {1}",
            ["Nothing installed from {0}:"] = "Nichts von {0} installiert:",
            ["Nothing installed from {0}: the folder or file does not exist."] = "Nichts von {0} installiert: Der Ordner bzw. die Datei existiert nicht.",
            ["Nothing installed from {0}: give a folder, a zip file, a SKILL.md or a web address."] =
                "Nichts von {0} installiert: Bitte einen Ordner, eine Zip-Datei, eine SKILL.md oder eine Webadresse angeben.",
            ["The folder contains more than {0} files."] = "Der Ordner enthält mehr als {0} Dateien.",
            ["Installing skills from {0}…"] = "Skills von {0} werden installiert …",
            // prefill (becomes the user's message)
            ["Regarding this code{0}:"] = "Zu diesem Code{0}:",
            ["Regarding the active editor ({0}): "] = "Zum aktiven Editor ({0}): ",
            ["Regarding {0}: "] = "Zu {0}: ",
            [" from the {0} window"] = " aus dem {0}-Fenster",
            // external tools (MCP)
            ["MCP server name \"{0}\": use 1–24 letters, digits, _ or -, starting with a letter."] =
                "Name des MCP-Servers „{0}“: 1–24 Buchstaben, Ziffern, _ oder -, beginnend mit einem Buchstaben.",
            ["MCP server {0}: the URL must be an http(s) URL, e.g. http://server:8000/mcp"] = "MCP-Server {0}: Die URL muss eine http(s)-URL sein, z. B. http://server:8000/mcp",
            ["MCP server {0}: every header line must look like \"Name: value\"."] = "MCP-Server {0}: Jede Header-Zeile muss die Form „Name: Wert“ haben.",
            ["Two MCP servers are named {0}: the names must be different."] = "Zwei MCP-Server heißen {0}: Die Namen müssen verschieden sein.",
            ["MCP server {0}: {1}"] = "MCP-Server {0}: {1}",
            ["MCP server {0} rejected the connection ({1}). Check the URL: it is usually the server address followed by /mcp (or /sse for older servers)."] =
                "MCP-Server {0} hat die Verbindung abgelehnt ({1}). Prüfen Sie die URL: meist die Serveradresse gefolgt von /mcp (bei älteren Servern /sse).",
            ["MCP server {0} did not answer {1} within {2} s."] = "MCP-Server {0} hat {1} nicht innerhalb von {2} s beantwortet.",
            ["MCP server {0} refused access (HTTP {1}). Check the headers (e.g. Authorization) in the settings."] =
                "MCP-Server {0} verweigert den Zugriff (HTTP {1}). Prüfen Sie die Header (z. B. Authorization) in den Einstellungen.",
            ["MCP server {0} answered with HTTP {1} {2}"] = "MCP-Server {0} antwortete mit HTTP {1} {2}",
            ["MCP server {0} closed the connection without an answer."] = "MCP-Server {0} hat die Verbindung ohne Antwort geschlossen.",
            ["MCP server {0} sent an invalid answer: {1}"] = "MCP-Server {0} hat eine ungültige Antwort gesendet: {1}",
            ["The connection to MCP server {0} was interrupted while waiting for the answer: {1}"] = "Die Verbindung zu MCP-Server {0} wurde beim Warten auf die Antwort unterbrochen: {1}",
            ["MCP server {0} did not open its event stream."] = "MCP-Server {0} hat seinen Ereignisstrom nicht geöffnet.",
            ["MCP server {0} did not send the endpoint event of the HTTP+SSE transport."] = "MCP-Server {0} hat das endpoint-Ereignis des HTTP+SSE-Transports nicht gesendet.",
            ["MCP server {0} reported an error: {1}"] = "MCP-Server {0} meldet einen Fehler: {1}",
            ["MCP server {0} did not answer within 45 s."] = "MCP-Server {0} hat nicht innerhalb von 45 s geantwortet.",
            ["MCP server {0} is not available: {1} Its tools cannot be used for now."] = "MCP-Server {0} ist nicht verfügbar: {1} Seine Tools können vorerst nicht verwendet werden.",
            ["MCP server {0} is not connected any more (settings changed or connection lost)."] = "MCP-Server {0} ist nicht mehr verbunden (Einstellungen geändert oder Verbindung verloren).",
            ["Call {0} on {1} (changes data in the external system)"] = "{0} auf {1} aufrufen (ändert Daten im externen System)",
            ["{0} marks this tool as destructive: it may delete or overwrite data there."] = "{0} kennzeichnet dieses Tool als destruktiv: Es kann dort Daten löschen oder überschreiben.",
            ["{0} reported an error:"] = "{0} meldet einen Fehler:",
            ["Timed out after 45 s."] = "Zeitüberschreitung nach 45 s.",
            // team MCP configuration
            ["{0}: not found"] = "{0}: nicht gefunden",
            ["The team MCP configuration {0} was not found."] = "Die Team-MCP-Konfiguration {0} wurde nicht gefunden.",
            ["{0}: none (optional)"] = "{0}: keine (optional)",
            ["{0}: no \"mcpServers\" object"] = "{0}: kein \"mcpServers\"-Objekt",
            ["{0}: {1} server(s)"] = "{0}: {1} Server",
            ["skipped or incomplete: {0}"] = "übersprungen oder unvollständig: {0}",
            ["{0}: cannot be read: {1}"] = "{0}: kann nicht gelesen werden: {1}",
            ["The team MCP configuration could not be read: {0}"] = "Die Team-MCP-Konfiguration konnte nicht gelesen werden: {0}",
            ["{0}: environment variable {1} is not set"] = "{0}: Umgebungsvariable {1} ist nicht gesetzt",
            ["{0}: a program started by the client (stdio) – the plug-in only connects to HTTP servers"] =
                "{0}: ein vom Client gestartetes Programm (stdio) – das Plug-in verbindet sich nur mit HTTP-Servern",
            ["{0}: no url"] = "{0}: keine url",
            ["Team MCP configuration (mcp.json)"] = "Team-MCP-Konfiguration (mcp.json)",
            ["{0} is not in the team MCP configuration any more."] = "{0} ist nicht mehr in der Team-MCP-Konfiguration.",
            // MCP prompts and resources
            ["The MCP server {0} no longer offers the prompt {1}."] = "Der MCP-Server {0} bietet den Prompt {1} nicht mehr an.",
            ["/{0} needs: {1}"] = "/{0} braucht: {1}",
            ["(values in this order, or name=value)"] = "(Werte in dieser Reihenfolge oder name=wert)",
            ["The prompt {0} of {1} returned no text."] = "Der Prompt {0} von {1} lieferte keinen Text.",
            ["There is no command /{0}: the MCP server does not offer this prompt or is not connected."] =
                "Es gibt keinen Befehl /{0}: Der MCP-Server bietet diesen Prompt nicht an oder ist nicht verbunden.",
            ["{0} has no resource \"{1}\"."] = "{0} hat keine Ressource „{1}“.",
            ["Available: {0}"] = "Verfügbar: {0}",
            ["MCP server {0}: resources"] = "MCP-Server {0}: Ressourcen",
            ["MCP resource"] = "MCP-Ressource",
            ["Commands named `/server:prompt` are prompts of your MCP servers; `@server:name` attaches a resource of an MCP server."] =
                "Befehle der Form `/server:prompt` sind Prompts Ihrer MCP-Server; `@server:name` hängt eine Ressource eines MCP-Servers an.",
            ["Note: \"Auto approve SQL\" is on and MCP servers are connected. Text from external systems (e.g. a ticket) could make the agent run SQL without asking you. Consider turning auto approve off."] =
                "Hinweis: „SQL automatisch zulassen“ ist an und MCP-Server sind verbunden. Text aus externen Systemen (z. B. ein Ticket) könnte den Agent dazu bringen, SQL ohne Rückfrage auszuführen. Erwägen Sie, das automatische Zulassen auszuschalten.",
            // 0.9.0
            ["active editor"] = "aktiver Editor",
            ["new window"] = "neues Fenster",
            ["memory"] = "Gedächtnis",
            ["Memory"] = "Gedächtnis",
            ["1 entry"] = "1 Eintrag",
            ["{0} entries"] = "{0} Einträge",
            ["PL/SQL block"] = "PL/SQL-Block",
            ["The file {0} cannot be opened: it no longer exists or is not in the project folder."] =
                "Die Datei {0} kann nicht geöffnet werden: Sie existiert nicht mehr oder liegt nicht im Projektordner.",
            ["PL/SQL Developer could not open {0}."] = "PL/SQL Developer konnte {0} nicht öffnen.",
            ["{0} lines"] = "{0} Zeilen",
            ["Lines {0}–{1}"] = "Zeilen {0}–{1}",
            ["Line {0}"] = "Zeile {0}",
            ["selection in {0}"] = "Auswahl im {0}",
            ["To stop it, a user with the ALTER SYSTEM privilege can run {0}"] = "Abbrechen kann sie ein Benutzer mit dem Recht ALTER SYSTEM mit {0}",
            ["To end it, a user with the ALTER SYSTEM privilege can run {0} (this also ends the agent's session)."] =
                "Beenden kann sie ein Benutzer mit dem Recht ALTER SYSTEM mit {0} (das beendet auch die Sitzung des Agenten).",
            ["{0} was skipped. Its database statement keeps running in the agent's session until Oracle finishes it; the agent's next database access waits for it."] =
                "{0} wurde übersprungen. Seine Datenbankanweisung läuft in der Sitzung des Agenten weiter, bis Oracle sie beendet; der nächste Datenbankzugriff des Agenten wartet darauf.",
            ["{0} did not finish within {1} s, so the agent stopped waiting. The database statement keeps running in the agent's session until Oracle finishes it; the agent's next database access waits for it."] =
                "{0} war nach {1} s nicht fertig, der Agent wartet nicht mehr darauf. Die Datenbankanweisung läuft in der Sitzung des Agenten weiter, bis Oracle sie beendet; der nächste Datenbankzugriff des Agenten wartet darauf.",

            // 0.14.0: retries, broken-off answers, compaction inside a request, change summary, COMMIT, Always Allow scopes
            ["The model request failed ({0}). Trying again in {1} s (attempt {2} of {3})."] =
                "Die Anfrage an das Modell ist fehlgeschlagen ({0}). Neuer Versuch in {1} s (Versuch {2} von {3}).",
            ["the server sent nothing for {0} s"] = "der Server hat {0} s lang nichts gesendet",
            ["the server reported an error: {0}"] = "der Server hat einen Fehler gemeldet: {0}",
            ["the connection closed before the answer was complete"] = "die Verbindung wurde vor dem Ende der Antwort geschlossen",
            ["The model's answer broke off before any of it arrived ({0})."] = "Die Antwort des Modells brach ab, bevor etwas davon ankam ({0}).",
            ["The connection to the model broke off during the answer ({0}); continuing automatically ({1})."] =
                "Die Verbindung zum Modell ist während der Antwort abgebrochen ({0}); wird automatisch fortgesetzt ({1}).",
            ["The connection to the model broke off during the answer ({0}), so it is incomplete. Send \"continue\" to let the agent go on."] =
                "Die Verbindung zum Modell ist während der Antwort abgebrochen ({0}), die Antwort ist unvollständig. Mit „weiter“ arbeitet der Agent weiter.",
            ["the connection broke off"] = "Verbindung abgebrochen",
            ["The model wrote a call of {0} with arguments the server could not read; it was asked to send it again."] =
                "Das Modell hat einen Aufruf von {0} mit Argumenten geschrieben, die der Server nicht lesen konnte; es wurde gebeten, ihn erneut zu senden.",
            ["Compacting the earlier steps of this request…"] = "Die bisherigen Schritte dieser Anfrage werden zusammengefasst…",
            ["The model summarizes the earlier steps of this request"] = "Das Modell fasst die bisherigen Schritte dieser Anfrage zusammen",
            ["new file"] = "neue Datei",
            ["file changed"] = "Datei geändert",
            ["editor window edited"] = "Editorfenster geändert",
            ["dropped"] = "gelöscht",
            ["created"] = "angelegt",
            ["compiled"] = "kompiliert",
            ["uncommitted"] = "nicht festgeschrieben",
            ["committed"] = "festgeschrieben",
            ["rolled back"] = "zurückgerollt",
            ["session closed – check"] = "Sitzung geschlossen – bitte prüfen",
            ["executed"] = "ausgeführt",
            ["… and {0} more"] = "… und {0} weitere",
            ["This statement commits the open transaction: its changes can no longer be rolled back or rewound."] =
                "Diese Anweisung schreibt die offene Transaktion fest (COMMIT): Ihre Änderungen lassen sich dann nicht mehr zurückrollen oder zurückspulen.",
            ["This statement rolls back every uncommitted change of the session."] = "Diese Anweisung rollt alle nicht festgeschriebenen Änderungen der Sitzung zurück.",
            ["edits of the editor windows"] = "Änderungen in den Editorfenstern",
            ["writes of project files"] = "Schreiben von Projektdateien",
            ["running unit tests"] = "Ausführen von Unit-Tests",
            ["calls of {0} on {1}"] = "Aufrufe von {0} auf {1}",
            ["statements of this kind"] = "Anweisungen dieser Art",
            ["compiling {0}"] = "Kompilieren von {0}",
            ["compiling PL/SQL"] = "Kompilieren von PL/SQL",
            ["INSERT, UPDATE and MERGE on {0}"] = "INSERT, UPDATE und MERGE auf {0}",
            ["INSERT, UPDATE and MERGE statements"] = "INSERT-, UPDATE- und MERGE-Anweisungen",
            ["CREATE, ALTER and COMMENT of {0}"] = "CREATE, ALTER und COMMENT von {0}",
            ["CREATE, ALTER and COMMENT statements"] = "CREATE-, ALTER- und COMMENT-Anweisungen",
            ["anonymous PL/SQL blocks"] = "anonyme PL/SQL-Blöcke",
            ["restoring {0} from a backup"] = "Wiederherstellen von {0} aus einer Sicherung",
            ["restoring backups"] = "Wiederherstellen von Sicherungen",
            ["recompiling invalid objects"] = "Neukompilieren ungültiger Objekte",
            ["measuring data changes (rolled back afterwards)"] = "Messen von Datenänderungen (danach zurückgerollt)",
            ["{0} statements"] = "{0}-Anweisungen",
        };
    }
}
