# Bakasable Nav

Un navigateur web pour Windows, léger, soigné, pensé pour les joueurs et pour la vie privée.

> Projet en cours de construction (version 0.4).

## Télécharger

1. Va dans [**Releases**](https://github.com/MonsieurPlot1/BakasableNav/releases/latest) et télécharge `BakasableNav.exe` (un seul fichier, rien à installer).
2. Range-le où tu veux (Bureau, Documents…) et double-clique dessus.
3. C'est tout : à partir de la version 0.3.0, le navigateur se met à jour tout seul.

Il faut Windows 10 ou 11 en 64 bits.

**Windows affiche « Windows a protégé votre ordinateur » ?** C'est normal pour un petit programme récent qui n'a pas de certificat payant.
Clique sur **Informations complémentaires**, puis sur **Exécuter quand même**. Le code complet est visible ici même, sur cette page.

## Ce qu'il fait

- **Onglets** de même largeur sous la barre d'outils, et **barre d'adresse** qui comprend une adresse ou une recherche (DuckDuckGo).
  - Quand il y en a beaucoup, la molette fait défiler la barre des onglets.
  - Une seule fenêtre : relancer le navigateur, ou ouvrir un lien avec lui, ajoute un onglet à celle qui est déjà ouverte.
  - Si le moteur des pages plante, il redémarre tout seul et rouvre tes onglets.
- **Recherche Bakasable** 🔎 : la barre d'adresse et la page Nouvel onglet répondent elles-mêmes à certaines choses. Tout est calculé sur ton PC, rien n'est envoyé pendant que tu tapes.
  - **Raccourcis** : `yt minecraft` cherche sur YouTube, `wiki volcan` sur Wikipédia. Le mot tout seul ouvre le site.
    - Fournis : `yt` YouTube, `tw` Twitch, `wiki` Wikipédia, `g` Google, `img` images, `gmap` Google Maps, `trad` traduction, `stm` Steam, `rbx` Roblox, `rdt` Reddit, `gh` GitHub, `amz` Amazon.
    - Les tiens s'ajoutent dans la bulle ⚙ : un mot et l'adresse du site. Pour chercher directement sur le site, colle l'adresse de sa page de résultats pour le mot « test ».
  - **Calculs** : `125*4`, `20% de 50` ou `80 + 10%` affichent le résultat sous la barre.
  - Tout le reste part vers DuckDuckGo, comme avant. La deuxième ligne de la liste (flèche bas) cherche toujours le texte tel quel.
- **Design inspiré des règles d'Apple** (Human Interface Guidelines), adapté à Windows :
  - adresse au centre, avec juste le nom du site au repos ;
  - boutons regroupés dans des pilules arrondies ;
  - effet verre Mica de Windows 11 ;
  - thème **clair ou sombre qui suit Windows**.
  - Les polices et icônes d'Apple ne sont autorisées que sur les appareils Apple : le navigateur utilise donc celles de Windows (Segoe UI Variable, Segoe Fluent Icons).
- **Couleur au choix** 🎨 : au premier lancement, tu choisis la couleur du navigateur.
  - Huit couleurs sont proposées : bleu, violet, rose, rouge, orange, vert, turquoise et graphite.
  - Tu peux aussi fabriquer la tienne avec le **mélangeur** : carré de nuances, barre des teintes, ou code couleur (#3A7BFF).
  - Elle colore les boutons actifs, les pastilles, les interrupteurs et la page Nouvel onglet. Elle teinte légèrement la barre et les onglets, et elle sert aussi pour l'icône dans la barre des tâches.
  - Le bouton ⚙ **Réglages** la change à tout moment, en direct.
- **Pisteurs bloqués** : protection stricte du moteur.
- **Bloqueur de pubs** 🛡 : les demandes vers les serveurs de pubs et de pistage sont refusées.
  - Il utilise les listes EasyList, EasyPrivacy et Liste FR, téléchargées au premier lancement depuis easylist.to puis mises à jour tous les 4 jours.
  - Le bouclier affiche le nombre d'éléments bloqués sur la page.
  - Les fenêtres qui s'ouvrent toutes seules, sans que tu aies cliqué, sont bloquées aussi.
  - **YouTube** : YouTube envoie ses pubs depuis ses propres serveurs, donc les listes ne suffisent pas. Un petit script, ajouté aux pages YouTube, s'en charge :
    - il retire les pubs vidéo avant que le lecteur les voie ;
    - il cache les encarts « Sponsorisé » ;
    - il passe tout seul une pub qui arriverait quand même ;
    - il enlève la fenêtre « les bloqueurs de pubs ne sont pas autorisés ».
  - Si un site ne marche plus bien, un interrupteur coupe le blocage pour ce site seulement.
  - Limites :
    - une pub bloquée peut laisser un emplacement vide ;
    - YouTube change souvent sa façon de faire : le script devra parfois être mis à jour.
- **Son des onglets** 🔊 : un petit haut-parleur apparaît sur l'onglet qui fait du bruit. Un clic coupe ou remet le son.
- **Mises à jour automatiques** : peu après le lancement, le navigateur demande à GitHub s'il existe une nouvelle version. Seule l'adresse IP de ton PC est vue par GitHub, comme pour n'importe quelle page.
  - S'il y en a une, elle se télécharge en fond, et on vérifie que le fichier est bien celui publié ici (empreinte SHA-256).
  - Un bouton **Mettre à jour** apparaît : un clic redémarre le navigateur dans la nouvelle version, avec tes onglets.
  - Si tu ne cliques pas, elle s'installe toute seule au lancement suivant. Rien ne redémarre jamais en pleine partie.
  - Si le fichier est rangé dans un dossier protégé (comme Program Files), le bouton **Nouvelle version** ouvre la page de téléchargement à la place.
- **HTTPS forcé** : un site en HTTP est ouvert en HTTPS. Si le site ne sait pas faire, une barre te prévient et te laisse choisir.
- **Cookies effacés à la fermeture**, ainsi que les données des sites visités, le cache et l'historique. Seuls les sites que tu gardes avec l'étoile ★ sont épargnés, pour rester connecté à Discord, Steam…
  - Si le PC s'éteint avec le navigateur ouvert, le ménage est fait au lancement suivant.
- **Mode jeu** 🎮 (activé par défaut) : les onglets cachés s'endorment après 10 secondes. Quand tu réduis la fenêtre, tout s'endort, le navigateur passe en priorité basse et rend sa propre mémoire à Windows. Un onglet qui joue du son n'est jamais endormi : il est seulement allégé, et ta musique continue.
- Le moteur n'enregistre **ni mots de passe ni formulaires**.
- **Téléchargements rapides** ⬇ : les fichiers de 4 Mo et plus sont découpés en 8 morceaux téléchargés en même temps. Quand un morceau est fini, sa connexion vient aider le plus lent. Si le serveur refuse autant de connexions, le nombre baisse tout seul. Pause, reprise, annulation, et « Réessayer » qui reprend là où ça s'est arrêté.
  - Les petits fichiers et les cas particuliers passent par le moteur du navigateur (avec SmartScreen).
  - Si le lien a expiré, « Réessayer » en redemande un au site et continue le même fichier.
  - Fermer l'onglet n'arrête pas le téléchargement. Fermer le navigateur demande d'abord ton accord.
  - Chaque fichier reçoit la marque « vient d'Internet » : Windows et l'antivirus le vérifient à l'ouverture.

## Prévu

- Coffre à mots de passe chiffré.
- Plus de réglages dans la bulle ⚙, liste des sites gardés, favoris.

## Raccourcis

| Touche | Action |
|---|---|
| Ctrl+T | Nouvel onglet |
| Ctrl+W / clic molette sur l'onglet | Fermer l'onglet |
| Ctrl+L ou F6 | Aller dans la barre d'adresse |
| Ctrl+Tab / Ctrl+Maj+Tab | Onglet suivant / précédent |
| F5 ou Ctrl+R | Actualiser |
| Échap | Fermer la bulle ouverte, ou quitter la barre d'adresse |
| Alt+← / Alt+→ | Précédent / suivant |

## Le moteur

Bakasable Nav utilise **WebView2**, le moteur Chromium déjà intégré à Windows 10 et 11.
Windows le met à jour tout seul, donc les failles de sécurité sont corrigées sans attendre une nouvelle version du navigateur.

## Compiler et lancer

Il faut Windows 10 ou 11 et le [SDK .NET 10](https://dotnet.microsoft.com/download).

```powershell
dotnet run
```

Pour fabriquer le fichier unique à partager (dans le dossier `publish`) :

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Les réglages et le profil sont rangés dans `%LOCALAPPDATA%\BakasableNav`.

Pour sortir une mise à jour :
1. Augmente `<Version>` dans `BakasableNav.csproj`.
2. Fabrique le fichier unique comme ci-dessus.
3. Crée une Release GitHub avec l'étiquette `vX.Y.Z` (la même version) et le fichier joint `BakasableNav.exe`. Ce nom exact compte.

Les navigateurs déjà installés la trouvent tout seuls.

## Licence

[MIT](LICENSE) : tu peux utiliser, modifier et repartager le code, en gardant la mention de l'auteur.
