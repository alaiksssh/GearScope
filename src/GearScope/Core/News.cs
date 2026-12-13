using System;
using System.Collections.Generic;
using System.Linq;

namespace GearScope
{
    /// <summary>
    /// "What's new", as in ClipShelf and FileDeck: shown once on the dashboard after an update, and
    /// from Settings at any time. Each version lists its news here, the newest first; the arrows of the
    /// window go through older versions. A version without news shows nothing after an update and is
    /// marked as seen. The texts sit here in both languages, next to their version and day, as in
    /// .claude/notes, rather than in Loc.cs: add the new version here when it is built.
    /// </summary>
    public static class News
    {
        public sealed class Item
        {
            public string Glyph, Fr, En;
            public string Text => Loc.Current == "fr" ? Fr : En;
        }

        public sealed class Entry
        {
            public Version Version;
            /// <summary>The day it came out; publish.cjs gives GitHub the same day.</summary>
            public DateTime Date;
            public Item[] Items;
        }

        static Item I(string glyph, string fr, string en) => new Item { Glyph = glyph, Fr = fr, En = en };

        static Entry E(string version, string day, params Item[] items) =>
            new Entry { Version = Version.Parse(version), Date = DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture), Items = items };

        /// <summary>Newest first.</summary>
        public static readonly Entry[] All = new[]
        {
            E("1.1.8", "2026-12-13",
                I("", "Les widgets reviennent au démarrage là où ils étaient, même après un arrêt de Windows ou un écran encore en veille : seul le fait de les fermer toi-même les laisse fermés.",
                    "Widgets come back at start where they were, even after Windows shut down or with a screen still asleep: only closing them yourself keeps them closed.")),
            E("1.1.7", "2026-12-07",
                I("", "La fenêtre prend l'allure de ClipShelf, FileDeck et HubStation : les pages dans une colonne à gauche, la version à côté du nom, et les boutons de Windows en haut à droite.",
                    "The window takes the look of ClipShelf, FileDeck and HubStation: the pages in a column on the left, the version next to the name, and Windows' buttons at the top right."),
                I("", "L'installation se fait d'un clic, comme pour les autres apps : une petite fenêtre avec sa barre de progression, puis le raccourci sur le bureau et GearScope s'ouvre tout seul.",
                    "Installing takes one click, as for the other apps: a small window with its progress bar, then the desktop shortcut, and GearScope opens by itself.")),
            E("1.1.6", "2026-12-07",
                I("",
                    "Plus besoin de lancer GearScope pour le voir sur le téléphone : HubStation le démarre en arrière-plan, sans fenêtre ni widgets, et il se ferme tout seul 5 minutes après le départ du téléphone. Lancé sur le PC entre-temps, il redevient le GearScope habituel.",
                    "No need to start GearScope to see it on the phone: HubStation starts it in the background, without a window or widgets, and it quits by itself 5 minutes after the phone left. Started on the PC meanwhile, it becomes the usual GearScope.")),
            E("1.1.5", "2026-12-07",
                I("",
                    "Le PC sur ton téléphone, à travers HubStation : processeur, carte graphique, mémoire, réseau, disques, batteries des appareils sans fil et musique en cours, en direct. Ouvre GearScope depuis les outils de HubStation sur le téléphone.",
                    "Your PC on your phone, through HubStation: processor, graphics, memory, network, drives, batteries of wireless devices and the music playing, live. Open GearScope from HubStation's tools on the phone.")),
            E("1.1.4", "2026-12-07",
                I("",
                    "Une nouvelle version s'annonce dans une fenêtre, comme dans ClipShelf et FileDeck : ce qu'elle apporte, puis la barre de son téléchargement. Fermée, elle attend en bas à droite du tableau de bord.",
                    "A new version shows in a window, as in ClipShelf and FileDeck: what it brings, then the bar of its download. Closed, it waits at the bottom right of the dashboard."),
                I("",
                    "Ces nouveautés s'affichent une fois après chaque mise à jour. Les flèches parcourent les versions précédentes, et elles se rouvrent depuis les Réglages.",
                    "This news shows once after each update. The arrows go through older versions, and it opens again from Settings.")),
            E("1.1.3", "2026-12-06",
                I("", "Nouveau logo, assorti à ClipShelf, FileDeck et HubStation.", "New logo, matching ClipShelf, FileDeck and HubStation."),
                I("", "Le code de passage depuis PeriphMonitor et des anciens skins Rainmeter est retiré.",
                    "The code that moved PeriphMonitor and the old Rainmeter skins over to GearScope is removed.")),
            E("1.1.2", "2026-12-06",
                I("", "Un casque qui ne dit pas qu'il charge (comme l'Arctis Nova 5) s'affiche en charge quand son niveau de batterie monte.",
                    "A headset that never reports charging (such as the Arctis Nova 5) shows as charging when its battery level rises.")),
            E("1.1.1", "2026-12-06",
                I("", "Les thèmes deviennent un fond et une couleur principale, comme dans ClipShelf et FileDeck : sept fonds (Auto, Gris, Noir OLED, Océan, Pastel, Mono, Clair) et neuf couleurs. Ton ancien thème est repris.",
                    "Themes become a background and a main colour, as in ClipShelf and FileDeck: seven backgrounds (Auto, Grey, OLED black, Ocean, Pastel, Mono, Light) and nine colours. Your former theme is kept."),
                I("", "La mise à jour proposée donne le jour de sortie de chaque version.", "An update offered shows the day each version came out.")),
            E("1.1.0", "2026-12-06",
                I("", "PeriphMonitor s'appelle maintenant GearScope. Tes réglages, ton historique de batterie et tes jeux sont gardés.",
                    "PeriphMonitor is now called GearScope. Your settings, battery history and games are kept."),
                I("", "GearScope se met à jour tout seul : une nouvelle version se télécharge quand tu le demandes, puis s'installe avec « Installer et redémarrer » ou quand tu quittes GearScope. Jamais pendant un jeu en plein écran.",
                    "GearScope updates itself: a new version downloads when you ask for it, then installs with “Install and restart” or when you exit GearScope. Never during a full-screen game.")),
        };

        /// <summary>The news of <paramref name="version"/>, or null.</summary>
        public static Entry Of(Version version) => All.FirstOrDefault(e => e.Version == version);

        /// <summary>The version whose news waits to be shown after an update, or null.</summary>
        public static Version Pending =>
            Settings.Current.SeenVersion == Updater.Current.ToString() ? null : Updater.Current;

        /// <summary>
        /// At start: a first install has nothing new to tell (its welcome does that), so its version is
        /// marked as seen at once. A settings file written before 1.1.4 has no SeenVersion, but its tray
        /// tip was shown: that copy was updated, and gets the news.
        /// </summary>
        public static void Init()
        {
            if (Settings.Current.SeenVersion == null && !Settings.Current.TrayTipShown) Seen();
        }

        public static void Seen()
        {
            Settings.Current.SeenVersion = Updater.Current.ToString();
            Settings.Save();
        }
    }
}
