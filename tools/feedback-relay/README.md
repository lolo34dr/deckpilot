# Retours DeckPilot vers Discord

Le formulaire **Faire un retour** envoie le type, le titre, la description et un identifiant aléatoire enregistré dans `%LOCALAPPDATA%\DeckPilot\installation-id.txt`. Il reste identique entre les redémarrages et les mises à jour pour le même profil Windows. La version stable et la bêta partagent cet identifiant.

Pour un bug, le formulaire accepte un résultat attendu et une fréquence. Le bouton **Copier le texte** permet de conserver la description et le diagnostic sélectionné dans le presse-papiers.

Le diagnostic facultatif contient les versions de DeckPilot, de Windows et de .NET, l’état des macropads et de l’audio, jusqu’à vingt événements récents de la session et des extraits des journaux de démarrage et de firmware lorsqu’ils existent. L’utilisateur peut relire et modifier le rapport avant l’envoi. La capture de la fenêtre principale peut être prévisualisée puis jointe comme JPEG séparé. Le relais confirme la réception après la réponse de Discord.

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
