<p align="center">
  <a href="../../README.md">🇬🇧 English</a> ·
  <a href="README.fr.md">🇫🇷 Français</a>
</p>

# DeckPilot

J’ai créé DeckPilot pour configurer mon macropad DIY dans Windows sans figer chaque touche sur une seule application. Je choisis l’action, je la garde dans un profil, puis je peux la changer depuis le macropad.

DeckPilot fonctionne avec les cartes Arduino Leonardo ou Pro Micro compatibles qui envoient les touches **F13–F24**. Le firmware **1.2.0** prend en charge jusqu’à deux macropads, chacun avec son propre profil. L’interface de l’application est actuellement en français.

## Démarrage rapide

1. Télécharge et lance **[DeckPilot-Setup.exe](https://github.com/lolo34dr/deckpilot/releases/latest/download/DeckPilot-Setup.exe)**. Le runtime .NET est inclus.
2. Branche le macropad, démarre DeckPilot et ouvre **Macropads**. Chaque appareil connecté a sa propre carte sur cette page.
3. Clique sur une touche de la carte à configurer, puis choisis une action dans la bibliothèque à côté. Avec deux appareils, tu peux choisir une touche sur l’une ou l’autre carte ; leurs profils restent indépendants. Si l’ordre à l’écran ne correspond pas aux boutons, lance **Calibrer les touches**.
4. Avec le firmware 1.2.0, la première action assignée active le mode DeckPilot pour cet appareil. Les touches non configurées n’envoient alors plus F13–F24 ; repasse en mode clavier pour les utiliser directement.

## Les macropads et leurs actions sur une seule page

Dans **Macropads**, je vois chaque appareil connecté, son profil et ses douze touches. Je sélectionne une touche et je lui attribue une action depuis la bibliothèque sur la même page. Les réglages restent associés à la carte de l’appareil, et la mise en page s’empile dans les fenêtres étroites.

Les captures ci-dessous viennent de la **bêta 2.4.9**, avant la réunion de cette page dans la version 2.4.10. Je les garde comme exemples historiques ; l’interface actuelle est différente.

<details>
<summary>Anciennes captures de la bêta 2.4.9</summary>

![Ancienne disposition de DeckPilot avec un macropad](../media/macropad-one.png)

![Ancienne disposition de DeckPilot avec deux macropads](../media/macropad-two.png)
</details>

## Notes de version dans l’application

Depuis la version **2.4.10**, les notes de version sont intégrées à DeckPilot. Elles apparaissent au premier lancement de la version mise à jour et peuvent être rouvertes avec **Nouveautés**. L’historique complet et les téléchargements restent sur [GitHub Releases](https://github.com/lolo34dr/deckpilot/releases).

## Audio et préparation du matériel

Le soundboard, le filtre de microphone et **DeckPilot Atelier** restent des fonctions optionnelles, expliquées séparément :

- [Guide du soundboard et du microphone](../SOUNDBOARD.fr.md)
- [Guide utilisateur](../USER_GUIDE.fr.md)
- [DeckPilot Atelier](../FACTORY.md)
- [Câblage, compatibilité et récupération du firmware](FIRMWARE.fr.md)
- [Guide utilisateur détaillé (anglais)](../USER_GUIDE.md)
- [Feuille de route](../../ROADMAP.fr.md)
- [Historique des versions (anglais)](../../CHANGELOG.md)
- [Contribuer et signaler un problème](../../CONTRIBUTING.md)

## À savoir avant l’installation

L’installation demande les droits administrateur pour installer DeckPilot dans **Program Files**. Les exécutables publiés ne sont pas signés ; SmartScreen peut afficher un avertissement. Setup vérifie aussi si le pilote tiers signé VB-CABLE est présent et l’installe s’il manque. Cette étape demande une connexion Internet et les droits administrateur. VB-CABLE ne sert qu’au soundboard.

Pendant que DeckPilot fonctionne, il écoute les touches F13–F24 dans la session Windows afin que le macropad puisse déclencher une action même quand une autre application est active. Les touches physiques F13–F24 du PC suivent la même configuration.

DeckPilot est sous licence [MIT](../../LICENSE). Pour signaler un bug ou proposer une amélioration, consulte la [liste des problèmes](https://github.com/lolo34dr/deckpilot/issues).
