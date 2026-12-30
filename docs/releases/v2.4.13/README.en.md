DeckPilot 2.4.13 makes startup, profile migrations, feedback reports, and Discord relay monitoring more reliable.

- DeckPilot keeps its profile editor available when an optional startup service, such as the keyboard hook, tray icon, or USB connection, cannot start. The diagnostic report records recent startup, device, and action events.
- Profile settings now carry a schema version. DeckPilot backs up the original settings before migrating them and refuses to overwrite a profile created by a newer version.
- Bug reports can include an expected result, reproduction frequency, and an optional previewable screenshot of the main window. The diagnostic report includes app state and runtime details, and masks Discord webhook URLs in log excerpts.
- The feedback relay validates screenshot uploads, logs Discord delivery failures, and exposes a health check for the Discord webhook without posting a message. GitHub Actions checks the relay health endpoints.

No firmware update or flash is needed.
