# Retours DeckPilot vers Discord

Le formulaire **Faire un retour** envoie le type, le titre, la description et un identifiant aléatoire enregistré dans `%LOCALAPPDATA%\DeckPilot\installation-id.txt`. Il reste identique entre les redémarrages et les mises à jour pour le même profil Windows. La version stable et la bêta partagent cet identifiant.

Le rapport facultatif joint à Discord contient la version de DeckPilot, la version de Windows, les erreurs récemment affichées et, s’ils existent, des extraits des journaux de démarrage et de téléversement du firmware. Le formulaire permet de relire et modifier ce rapport avant de l’envoyer. Le relais confirme la réception après la réponse de Discord.

1. Créez un webhook dans le salon Discord qui recevra les retours.
2. Sur la machine qui exécute le relais, définissez la variable d’environnement `DECKPILOT_DISCORD_WEBHOOK` avec l’URL complète du webhook. Gardez cette valeur côté serveur.
3. Depuis la racine du dépôt, lancez le relais avec `dotnet run --project tools/feedback-relay -- --urls http://127.0.0.1:5094`.
4. Sur Windows, démarrez DeckPilot depuis un terminal PowerShell qui a défini `$env:DECKPILOT_FEEDBACK_URL = 'http://127.0.0.1:5094/feedback'` si le relais tourne sur la même machine. Pour une instance distante, utilisez son URL HTTPS publique suivie de `/feedback`.

Le relais limite les tentatives à quatre par identifiant sur dix minutes, vingt par adresse de connexion et soixante au total par minute. Ces limites sont en mémoire et repartent à zéro au redémarrage du relais. L’identifiant aide à repérer les envois répétés, mais le relais ne l’utilise pas comme preuve d’identité. Si vous hébergez le relais derrière un proxy, appliquez aussi une limite par client au proxy, car le relais voit l’adresse de connexion du proxy.

## Lancer et tester sur Windows

Installez le SDK .NET 8 compatible avec `global.json`, puis ouvrez PowerShell à la racine du dépôt. Fermez toute instance de DeckPilot, y compris dans la zone de notification, avant de lancer le script.

- Envoyer un signalement fictif via le relais et afficher la confirmation de Discord :

  ```powershell
  powershell -NoProfile -File .\tools\feedback-relay\Start-Feedback.ps1 -SendTest
  ```

- Démarrer le relais et ouvrir DeckPilot pour utiliser le formulaire :

  ```powershell
  powershell -NoProfile -File .\tools\feedback-relay\Start-Feedback.ps1
  ```

Le script demande le webhook sans afficher sa valeur et arrête le relais à la fin du test ou quand vous quittez DeckPilot depuis la zone de notification. Le test utilise un identifiant fictif et un exemple de pièce jointe qui ne contient aucune donnée du PC. La variable qui contient le webhook est passée uniquement au relais.
