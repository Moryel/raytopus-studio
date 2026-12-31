Raytopus Studio · device definition files
=========================================

Every .json file in this folder and in %USERPROFILE%\.raytopus\cihazlar describes one device model: where its LEDs sit on
the product, what the lit surfaces look like and how the product is drawn. When a matching device is connected, this is used
instead of the generic drawing. Files in the user folder come first. A file that can't be read is skipped, the others keep
working. BENIOKU.txt is this text in Turkish.

The easiest way: select the device in Raytopus, correct the positions with the LED tool and click "Save layout as a
definition file".

All measurements are in millimetres; the top left corner is 0,0. Comments can be written with //.
Draw the product from your own measurements: do not copy the manufacturer's pictures, logo or program files.

Example:

{
  "name": "Example mouse",
  "match": { "usb": ["1532:0099"], "name": "Basilisk V3", "ledCount": 11 },
  "widthMm": 75,
  "heightMm": 130,
  "leds": [
    { "x": 42, "y": 104, "kind": "circle", "w": 15 },
    { "x": 43, "y": 35, "d": "M38,25 V45 M48,25 V45", "width": 2 }
  ],
  "strips": [
    { "leds": [2, 3, 4, 5, 6, 7, 8, 9, 10], "d": "M13,31 V92 C16,112 60,112 68,92 V31", "width": 3, "gap": 1.2 }
  ],
  "outline": [
    { "kind": "rect", "x": 0, "y": 0, "w": 75, "h": 130, "r": 30 },
    { "kind": "rect", "x": 39, "y": 23, "w": 8, "h": 24, "r": 3, "style": "metal" }
  ]
}


Which device (match)
--------------------
  usb        list of "VID:PID".
  name       text found in the device name. If given together with usb, both must match.
  pci        for graphics cards, list of "VID:DID:SVID:SDID". If the ID matches, the name is ignored.
  ledCount   if not 0, the number of LEDs must match too.

Product type (type): keyboard, mouse, mousemat, headset, motherboard, gpu, dram, cooler or ledStrip. The page and card of a
product whose lighting can't be controlled are built from this.


LED positions (can be combined)
-------------------------------
  A product without lighting has none of these: the file is only a drawing and outline is enough. See logitech-mx-master-4.json.

  leds         in the device's own LED order. [x, y] if only the position is known; if the lit surface is known too:
                 { "x": 42, "y": 104, "kind": "circle", "w": 15 }            circle (diameter w)
                 { "x": 20, "y": 30, "kind": "rect", "w": 13, "h": 7, "r": 2 }   rectangle (corner r)
                 { "d": "M10,10 L30,20 L10,30 Z" }                            filled path
                 { "d": "M10,10 H60", "width": 3 }                            line 3 mm thick
               x, y is the centre of the LED and can be left out when a path is given. "key": true draws it like a key.
  ledsByName   by LED name: { "Logo": [40, 60], "Key: A": { "x": 40, "y": 60, "w": 18 } }. For devices whose order can change.
  strips       light strip: LEDs are placed in order along the path d, from its start.
                 width  thickness of the light
                 gap    space between LEDs
                 leds   LED numbers (from 0) or zone: a zone name; without either, all LEDs
               If leds gives the positions too, the path only sets the shape of the light.
  keyboard     { "x": 14, "y": 17 }. Position and size of the keys come from the LED names ("Key: A"); x, y is the top left
               corner of the key area. The matching built-in layout is used (full size, 80%, 75%, 60%; ISO or ANSI). For a
               different keyboard rows can be written, the unit here is one key width (1 = 19.05 mm):
                 "rows": [ { "x": 0, "y": 1.25, "keys": ["Tab:1.5", "Q", "W", 0.25, "Enter:iso"] } ]
                 "Name:2" is two units wide, "Name:1:2" is two rows high, "Enter:iso" is the L-shaped Enter, a number is a gap,
                 "Fn|Menu" means the key here has one of the two names.

  LEDs without a position in the definition are drawn in a row under the device. Strips and fans connected to the ARGB
  channels of devices such as motherboards are added by Raytopus and are not written here.


Drawing of the product (outline), bottom to top
-----------------------------------------------
  kind    "rect" (x, y, w, h, corner r), "circle" (x, y, w), "path" (d) or "fan" (x, y, diameter w; an unlit fan with blades)
  style   "body" (default), "panel" cover or button, "recess", "metal", "detail" thin line,
          "screen" (on a Kraken the liquid temperature is written in the middle of it)

  The path (d) uses SVG path syntax: M, L, H, V, C, A, Z. Upper case is absolute, lower case is relative to the previous point.


Product made of equal parts (repeat)
------------------------------------
  Such as memory modules: the file describes one part from the front, leds or strips give the LEDs of that part.
  "repeat": [9, 15] draws each part behind the previous one, 9 mm to the right and 15 mm up; Raytopus knows how many there are.
  This drawing is used only on cards and on the product page, in the studio modules are shown as they stand in the case.
  See corsair-vengeance-rgb-rt.json.


Razer Chroma order (chromaSlots)
--------------------------------
  While Synapse is running, Razer devices are driven through Chroma. If the order there differs from the device's LED order,
  write the LED number for each slot (-1: empty). See razer-firefly-v2.json.

Limits
------
  A file can be at most 4 MB, with at most 4096 LEDs, 512 keys and 256 strips. Measurements go up to 10,000 mm, a path up to 100,000 characters.
