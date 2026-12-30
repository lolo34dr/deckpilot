> Il s'agit d'une traduction automatique des notes de sortie complètes. L'original anglais est la référence.

DeckPilot 2.4.13 rend le démarrage, les migrations de profil, les rapports de rétroaction et la surveillance des relais Discord plus fiable.

- DeckPilot L'éditeur de profil est disponible lorsqu'un service de démarrage optionnel, tel que le crochet clavier, l'icône de plateau ou la connexion USB, ne peut pas démarrer. Le rapport de diagnostic enregistre les événements récents de démarrage, de périphérique et d'action.
- Les paramètres du profil portent maintenant une version schématique. DeckPilot sauvegarde les paramètres d'origine avant de les migrer et refuse d'écraser un profil créé par une version plus récente.
- Les rapports de bogues peuvent inclure un résultat attendu, une fréquence de reproduction et une capture d'écran prévisualisable optionnelle de la fenêtre principale. Le rapport de diagnostic inclut les détails de l'état et de l'exécution de l'application, et masques Discord webhook URLs dans des extraits de journal.
- Le relais de rétroaction valide les téléchargements de capture d'écran, enregistre les échecs de livraison de Discord et expose un contrôle de santé pour le webhook Discord sans afficher de message. GitHub Actions vérifie les paramètres de santé du relais.

Aucune mise à jour du firmware ou flash n'est nécessaire.
