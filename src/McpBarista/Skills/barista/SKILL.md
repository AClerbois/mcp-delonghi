---
name: barista
description: Préparer une boisson avec la machine à café Barista. À utiliser quand l'utilisateur demande un café, une boisson lactée, de l'eau chaude, ou l'état de la machine (niveaux, préparation en cours).
---

# Barista

La machine Barista est pilotée par les tools `barista_*` de ce serveur. Ce skill décrit
comment enchaîner ces tools pour servir une boisson sans surprise.

## Avant de préparer

1. Appelez `show_coffee_machine` si l'utilisateur veut voir ou manipuler l'écran lui-même.
   Sinon, lisez la ressource `barista://machine/state` pour connaître l'état courant.
2. Dans l'état, vérifiez :
   - `powerOn` : si la machine est éteinte, allumez-la avec `barista_power` (`on: true`).
   - `brewing` : une seule préparation à la fois. Attendez sa fin ou proposez `barista_stop`.
   - `alert` : signale un réservoir presque vide (eau, grains ou lait).
3. Le champ `menu` de l'état donne les boissons disponibles et leur identifiant. N'inventez
   pas d'identifiant : utilisez ceux du menu.

## Choisir la boisson

- Taille `S`, `M` ou `L` : elle modifie la durée et la quantité d'eau.
- Intensité `douce`, `normale` ou `forte` : elle modifie la quantité de grains.
- Les boissons lactées (cappuccino, latte macchiato) consomment aussi du lait.
- Si l'utilisateur ne précise rien, gardez `M` et `normale` plutôt que de lui poser la question.

## Lancer la préparation

Appelez `barista_brew` avec `beverageId`, `size` et `intensity`.

- Le serveur demande lui-même confirmation à l'utilisateur quand c'est nécessaire : un
  réservoir insuffisant (il propose alors de remplir) ou une commande envoyée à la machine
  réelle. Ne posez pas la question à sa place et ne passez pas `confirmed: true` de votre
  propre initiative.
- Si le serveur répond qu'il faut rappeler avec `confirmed: true`, c'est que le client ne
  peut pas afficher la question : demandez l'accord de l'utilisateur dans la conversation,
  puis rappelez le tool.
- Passez `wait: true` pour ne répondre qu'une fois la boisson prête. La préparation dure de
  quelques secondes à plus d'une minute ; annuler l'appel arrête la préparation.

## Après la préparation

- `lastCompleted` indique la dernière boisson servie, `counters` le nombre servi par boisson.
- Si `alert` est renseigné, prévenez l'utilisateur et proposez `barista_refill`.

## Machine réelle

Quand le pont De'Longhi est activé, `barista_brew`, `barista_stop` et `barista_power`
agissent aussi sur la machine réelle. Les niveaux, le remplissage et la progression restent
simulés : ils ne reflètent pas les réservoirs réels. Le ristretto n'a pas de recette
équivalente sur la machine réelle.
