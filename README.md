# Flash Decompiler — G-Code Converter for FlashPrint 5

## About

**Flash Decompiler** is a simple, lightweight Windows 10/11 utility with **just one Convert button**. It converts `.gcode` files created in modern slicers (**Flash Studio Desktop**, **OrcaSlicer**, etc.) into a format that the older **FlashPrint 5** software can properly preview and print.

No installation, Python, or extra libraries are required — just download and run.

---

## Key Features

- **G-Code Format Conversion (`M83` → `M82`):** Translates modern relative extrusion commands into the classic absolute format that FlashPrint 5 understands, fixing missing preview lines and incorrect filament estimates.

- **Build Plate Boundary Check:** Automatically checks the startup test strip (purge line) and shifts it inward if it goes outside the printable area, preventing FlashPrint 5 from blocking the print.

- **One-Click Simplicity:** Drag and drop your `.gcode` file into the window and press **Convert** — or simply drop the file directly onto the `FlashDecompiler.exe` icon.

- **Bilingual Interface:** Automatically switches between **English** and **Russian** depending on your Windows language, and includes a built-in **Help (?)** window.

---

## Supported Printers

Designed for **FlashForge Adventurer 5M** (`220 × 220 mm` build plate). Also compatible with **Adventurer 5M Pro** and other FlashForge printers with the same build plate size.

---

## Download & Usage

1. Download `FlashDecompiler.exe` from the **[Releases](../../releases)** section.

2. Launch the program, drag your `.gcode` file into the window, and click **Convert**.

3. Open the converted file in **FlashPrint 5** and print as usual.

*(You can also build the `.exe` yourself from the `sources/` folder by running `build.bat` on any Windows 10/11 PC.)*

---
<img width="2720" height="1530" alt="FlashDecompiler-Sotware" src="https://github.com/user-attachments/assets/ce952855-0113-481c-b37f-60ebd0dba8fb" />
---

# RU

## О программе

**Flash Decompiler** — это простая и лёгкая утилита для Windows 10/11 с **всего одной кнопкой «Конвертировать»**. Она преобразует файлы `.gcode` из современных слайсеров (**Flash Studio Desktop**, **OrcaSlicer** и др.) в формат, который корректно открывает, отображает и печатает более старая программа **FlashPrint 5**.

Программа работает сразу после скачивания — устанавливать Python или дополнительные библиотеки не нужно.

---

## Основные возможности

- **Конвертация формата (`M83` → `M82`):** Переводит современный режим экструзии в классический формат, понятный FlashPrint 5, благодаря чему на предпросмотре отображаются все линии модели и корректный расход пластика.

- **Контроль границ печатной области:** Следит за тем, чтобы стартовая тестовая полоска не выходила за пределы рабочего стола, и аккуратно сдвигает её внутрь, чтобы FlashPrint 5 не выдавал ошибку.

- **Максимальная простота:** Перетащите файл `.gcode` в окно программы и нажмите **Конвертировать** — или просто перетащите файл мышкой прямо на значок `FlashDecompiler.exe`.

- **Двуязычный интерфейс:** Автоматически подстраивается под язык Windows (**русский** или **английский**) и содержит встроенную справку **Help (?)**.

---

## Совместимые принтеры

Создано для **FlashForge Adventurer 5M** (стол `220 × 220 мм`). Подходит также для **Adventurer 5M Pro** и других принтеров FlashForge с аналогичным размером рабочей области.

---

## Скачивание

1. Скачайте готовый `FlashDecompiler.exe` в разделе **[Releases](../../releases)**.

2. Запустите программу, перетащите файл `.gcode` в окно и нажмите **Конвертировать**.

3. Откройте обновлённый файл в **FlashPrint 5** и отправляйте на печать.

*(При желании `.exe` можно собрать самостоятельно из папки `sources/`, просто запустив `build.bat` на любом ПК с Windows 10/11.)*


