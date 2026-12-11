# Prompt de continuation — XOS

Tu reprends le projet XOS depuis l’archive complète jointe. Continue le travail existant dans le dépôt `XOS-Project/` ; ne recrée pas l’application depuis zéro et ne t’arrête pas après la phase 1. L’objectif initial demande de terminer les phases 1 à 10 dans l’ordre et de livrer une application Windows portable réellement utilisable, compilée, testée et documentée.

## Priorité UX donnée par l’utilisateur

Modernise le bureau en prenant comme inspiration la barre supérieure de macOS et un dock centré en bas, tout en gardant les repères et fonctions de Windows : menu Démarrer, applications épinglées, fenêtres internes, gestion des fichiers et interactions familières. L’utilisateur veut une interface nettement plus soignée et toutes les commandes visibles doivent réellement fonctionner.

Avant de modifier l’interface, lance le produit livré et constate son comportement. Le test UI précédent a été interrompu par l’utilisateur ; ne prétends donc pas que tous les parcours visuels ont été validés. Garde des commandes accessibles au clavier, une disposition correcte lorsque la fenêtre change de taille, une gestion du focus et de l’ordre des fenêtres fiable, ainsi qu’un affichage lisible avec les thèmes clair et sombre. Persiste les préférences et respecte les réglages existants. Évite de remplacer des fonctions existantes par une maquette statique.

## État du projet au moment de la remise

- Application WPF C#/.NET 10 x64, solution `XOS.slnx`.
- Projets : `src/XOS.Core`, `src/XOS.App`, `src/XOS.Updater`, `tests/XOS.Core.Tests`.
- Version de développement : `0.1.1`, surtout ne pas l’appeler version stable 1.0.
- 16 tests automatisés passent ; la solution compile en Release avec 0 avertissement et 0 erreur.
- Le paquet portable autonome est inclus. Il a été extrait et son stockage/profil ont été rouverts avec succès lors de deux lancements consécutifs.
- Stockage USB, profils, réglages JSON, SQLite, bureau WPF, explorateur, gestionnaire d’applications, lancement standard/géré, WebView2, sauvegarde/restauration vers un nouveau profil, staging de mises à jour, vérifications SHA-256 et rollback sont présents.
- Le flux d’installation d’une archive de mise à jour complète n’a pas encore été exécuté de bout en bout avec le helper de production.
- L’interface WPF n’a pas fait l’objet d’une revue manuelle complète, et aucun test sur un second PC n’a été réalisé.

Consulte `DEVELOPMENT_STATUS.md`, `README.md`, `ARCHITECTURE.md`, `USER_GUIDE.md` et `BUILD.md`, puis confirme les faits dans le code avant de poursuivre : ces documents peuvent devenir obsolètes.

## Limites à garder explicites

- XOS est un environnement de bureau Windows, pas un système qui démarre l’ordinateur. Les applications lancées héritent du contexte de sécurité Windows et peuvent écrire sur le PC hôte.
- WebView2 Runtime doit être disponible sur le PC Windows.
- Les archives de mise à jour ont des manifestes et des hashes mais aucune signature éditeur ; ne prétends pas que les hashes authentifient l’émetteur.
- XOS ne peut pas déclarer une application tierce portable sans preuves ou essais pertinents. Roblox, Discord et applications exigeant des services, pilotes ou droits administrateur ne doivent pas être présentés comme portables sans validation.
- Le profil n’est pas protégé par mot de passe ; ne stocke pas de secrets en clair.
- Les migrations de schéma SQLite après v1 restent à compléter.

## Façon de travailler

1. Inspecte d’abord le code et son état, puis établis un plan court des travaux manquants de la phase 1 à la phase 10.
2. Continue sans attendre une validation entre les phases. Implémente les fonctions réelles et améliore les parcours incomplets au lieu d’en rester aux documents ou aux écrans de démonstration.
3. Après chaque groupe cohérent de changements, compile et lance les tests adaptés ; corrige les erreurs avant de continuer. Ajoute des tests pour les règles de stockage, sauvegarde, mise à jour, retour arrière et persistance importantes.
4. Teste le ZIP de mise à jour complet sur un clone jetable du répertoire portable. Vérifie que le profil, les documents, les réglages, les applications, la base de données et les fichiers personnels ne changent pas. Provoque un échec d’installation pour vérifier le retour arrière.
5. Fais une revue interactive des boutons, menus, fenêtres et clavier. Si l’environnement permet un second PC ou une seconde identité Windows, réalise l’essai de transfert ; sinon indique précisément cette limite.
6. Fournis une nouvelle archive portable autonome et une archive source complète avec les scripts et documents à jour. Garde la version 0.x tant que les tests d’acceptation ne justifient pas `1.0.0`.

## Critères de livraison

Le bureau doit avoir une finition cohérente, se redimensionner proprement, garder des fenêtres utilisables, et offrir la barre supérieure et le dock décrits plus haut sans perdre les fonctions Windows. Les réglages survivent à un redémarrage. L’explorateur protège le stockage XOS. La sauvegarde et la mise à jour préservent les données, et un échec de mise à jour restaure les anciens fichiers. Les scripts reconstruisent et valident le paquet. Les guides expliquent clairement les prérequis, les limites et l’installation. Mets à jour `DEVELOPMENT_STATUS.md` avec les preuves observées, les tests et les tâches qui restent.
