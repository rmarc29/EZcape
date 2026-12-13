# EZcape - Tarkov Task Tracker

 
<!-- Optional: Replace with your own screenshot. You can upload an image to an issue on your repo and copy the link. -->

A modern, feature-rich, standalone desktop application for tracking your ***task*** progress in **Escape from Tarkov**. 

---

## 🆕 What's New in 1.1.0

*  🎨 **New look:** a darker, cleaner interface with a stash-style grid of tasks and a details panel.
*  ◆ **Main story tab:** follow the main story chapters added in Escape from Tarkov 1.0, step by step.
*  ✅ **"Available now" filter:** enter your level and only see the tasks you can take right now.
*  🎒 **Items to keep:** every item your remaining tasks ask for, in one list.
*  ⚔️ **PvP and PvE:** each mode has its own task list and its own progress.
*  📤 **Export / import:** save your progress to a file, as a backup or to move it to another PC.

Your progress from version 1.0 is picked up automatically: there is nothing to do.

---

## ✨ Features

EZcape isn't just a list. It's a full-featured tool designed to make your Tarkov wipes smoother and more organized.

### Tasks

*  📔 **Complete Task Database:** All tasks come from the [tarkov.dev](https://tarkov.dev) data API ([json.tarkov.dev](https://json.tarkov.dev/endpoints)). The task list is refreshed automatically once a day, or at any time with the **Refresh tasks** button, so new quests appear after a wipe or a patch.
*  ✅ **Available Now:** Type your in-game level in the **LEVEL** box, tick **Available now**, and EZcape only shows the tasks you can take: your level is high enough and their previous tasks are done. Locked tasks tell you why (e.g. *"Level 26 required · Complete first: Debut"*).
*  🔎 **Task Details:** Click a task to see its objectives, the items to bring, its requirements, its rewards and a link to its wiki page.
*  ♻️ **Powerful Filtering:** Quickly find what you need by filtering tasks by **name**, **trader** or **map**, and hide completed tasks.
*  ❗ **Key Quest Indicators:** Instantly see which tasks are required for "The Collector" (**Kappa**) or for unlocking **the Lightkeeper**.

### Items to Keep

*  🎒 **One list for your stash:** Every item still needed by the tasks you have not completed, with the total quantity and the tasks that need it. Items that must be **found in raid** are marked **FIR**.
*  🔍 Search by item or task name, sort by name, quantity or number of tasks, and limit the list to found-in-raid items or to the tasks available to you now.

### Main Story

*  ◆ **Story chapters as case files:** Each chapter of the main story opens on a dossier with its briefing, an objectives timeline you tick as you go, the branches that depend on your choices, rewards and guide notes.
*  🕶️ **Spoiler shield:** Objectives you have not reached yet stay redacted, and the points of no return and the four endings stay classified until you choose to reveal them. You can turn it off at any time.
*  📡 **Data source:** tarkov.dev does not publish the main story yet. Until it does, this tab is built from the community [Escape from Tarkov Fandom wiki](https://escapefromtarkov.fandom.com/wiki/Story_chapters), which may be incomplete or differ from the game; the app says so in the tab. EZcape will switch to tarkov.dev's official data as soon as it is available (your story progress will then start over, as the two sources do not name the steps the same way).

### Everything Else

*  ⚔️ **PvP and PvE:** Switch mode in the toolbar. Each mode has its own task list, player level and progress.
*  💾 **Persistent Progress:** Your progress is saved locally and kept when the task list is updated. If tarkov.dev cannot be reached, the last downloaded task list is used.
*  📤 **Export / Import:** Save the progress of the current mode (tasks and main story) to a file, and import it later or on another PC. Before an import, EZcape tells you what will be replaced and keeps a copy of your previous progress.
*  📈 **Progress Tracking:** Overall, Kappa, Lightkeeper and main story progress at a glance.
*  🔔 **Update Notifications:** EZcape checks GitHub for new releases at startup and shows what's new.
*  ☀️/🌚 **Light & Dark Modes:** Choose a theme that fits your setup. Your preference is saved automatically.

---

## 🚀 Getting Started

### 1. Download the Latest Release

The easiest way to get EZcape is to download the latest release directly from GitHub.

**[➡️ Download the latest version of EZcape here ⬅️](https://github.com/rmarc29/EZcape/releases/latest)**

Download the `EZcape.zip` file from the "Assets" section.

### 2. Unblock and Extract

1.  After downloading, **right-click** the `EZcape.zip` file and go to **Properties**.
2.  On the **General** tab, check the **"Unblock"** checkbox at the bottom and click OK. This tells Windows to trust the file.
3.  Now, right-click the `.zip` file again and choose **"Extract All..."**.

### 3. Run the App

Open the newly extracted folder and double-click `EZcape.exe`.

> [!NOTE]
> **Windows SmartScreen:** The first time you run the app, Windows might show a $\color{blue}{\textit{blue}}$ or $\color{red}{\textit{red}}$ "Windows protected your PC" screen. This is because the application is not yet signed with an expensive code-signing certificate.
>
> To run it, simply click **"More info"**, and then click the **"Run anyway"** button.

### Updating from 1.0

Download and extract the new version as above. Your completed tasks are imported automatically the first time you start 1.1.0 (as PvP progress), and the old progress file is kept as a backup in the same folder.

---

## 📁 Your Data

EZcape keeps everything in `%APPDATA%\EZcape` (paste this in the File Explorer address bar to open it): your settings, your progress for each mode, and the downloaded task and story data. Your progress never leaves your PC: the app only downloads data from tarkov.dev, the Fandom wiki and GitHub (to check for updates).

To back up your progress or move it to another PC, use the **Export** and **Import** buttons.

---

## 🙏 Credits

*  Task, trader, map and item data: [tarkov.dev](https://tarkov.dev).
*  Main story chapters and endings: the [Escape from Tarkov Fandom wiki](https://escapefromtarkov.fandom.com/wiki/Escape_from_Tarkov_Wiki) and its contributors, under [CC BY-SA](https://www.fandom.com/licensing). Text is adapted for display, and each chapter links back to its wiki page.
*  Fonts: [Russo One](https://fonts.google.com/specimen/Russo+One) and [JetBrains Mono](https://www.jetbrains.com/lp/mono/), both under the SIL Open Font License.

EZcape is a fan-made tool. It is not affiliated with or endorsed by Battlestate Games. Escape from Tarkov is a trademark of Battlestate Games.

---

## ❤️ Support the Project

If you find EZcape useful, please consider supporting its development! Any support helps me dedicate more time to adding new features.

**[☕ Buy Me a Coffee](https://buymeacoffee.com/rmarc29)**

---

## 📜 License

This project is licensed under the **GNU General Public License v3.0**. Please see the [LICENSE](LICENSE) file for full details.

In short, you are free to use, study, and share the software and its source code. If you distribute a modified version, you must also make your modified source code freely available under the same license.
