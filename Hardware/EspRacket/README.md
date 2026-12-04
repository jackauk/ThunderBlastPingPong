# ESP32 racket

A small ESP32 + motion sensor on a real racket, standing in for the racket phone. It speaks
the same protocol (`Script/PhoneProtocol.cs`) over Wi-Fi, so the host (phone or PC) treats it
exactly like the racket phone: the host's corner shows it as `ESP32 racket, connected over
Wi-Fi` with its messages a second, round trip and longest gap.

| File | What |
|---|---|
| `sketch.ino` | The firmware (Arduino core for ESP32, no extra libraries) |
| `diagram.json` | The Wokwi circuit: ESP32, MPU6050, buzz LED (stands in for the motor), centre button |

## Try it in Wokwi for VS Code

1. Build: in this folder run `pio run` (PlatformIO); it makes `.pio/build/esp32dev/firmware.bin`
   and `.elf`, which `wokwi.toml` points at. Build again after changing `sketch.ino`.
2. Open `diagram.json` in VS Code and press F1 → **Wokwi: Start Simulator**.
3. Run the game on the PC (Godot, the match): its corner should show `ESP32 racket, connected
   over Wi-Fi`. Click the MPU6050 in the diagram to turn the racket; the LED lights on a hit.

## Try it on wokwi.com

1. Open <https://wokwi.com>, start a new **ESP32** project.
2. Replace `sketch.ino` and `diagram.json` with these two files.
3. Start the simulation. It joins `Wokwi-GUEST` and prints to the serial monitor.
4. Click the MPU6050 to move its accelerometer / gyroscope sliders (the racket turning).

To reach the game on your PC the simulation needs Wokwi's **private gateway** (VS Code
extension, or `wokwigw`): the firmware then sends to `host.wokwi.internal`, the PC. With the
public gateway it runs, but cannot reach a game on your own network. Run the game on the PC
(it listens on UDP 47810 next to Bluetooth) and watch its top-right corner.

What the simulation cannot show: real Wi-Fi timing, a vibration motor (the LED lights for the
buzz, brighter for a harder hit), a compass.

## Real build

| Part | Notes |
|---|---|
| ESP32 dev board (or ESP32-C3 / S3 mini) | Wi-Fi |
| MPU6050 (or better: ICM-42688, BNO085) | I2C: SDA 21, SCL 22, 3.3 V |
| Vibration: ERM coin motor 3 V, or LRA + DRV2605L | see below |
| LiPo 3.7 V + TP4056 charger + 3.3 V regulator | the motor runs from the battery, not 3.3 V |
| Push button GPIO 4 to GND | "centre now" (optional: the middle is also taken by itself) |

**Mounting:** the sensor's **Y axis along the handle towards the head**, its **Z axis out of
the red (forehand) face**. The racket's axes are then the phone's (x right, y the nose, z out
of the screen = red), and the game's blade turns as the racket does.

**ERM motor (simple):**

```
battery + ──┬─────────┐
            │         │
         [motor]   1N5819 (stripe to +), across the motor
            │         │
            ├─────────┘
            │ drain
GPIO 25 ─[100 Ω]─ gate  AO3400 N-MOSFET   (100 kΩ gate to GND)
            │ source
GND ────────┘
```

**LRA (crisper, 5–10 ms to start):** a DRV2605L board on the same I2C (SDA 21, SCL 22), the
LRA on OUT+ / OUT−. Replace `buzz()` with a DRV2605L effect (Adafruit_DRV2605: effect 1 "strong
click" for a hard hit, 4 "sharp click 60 %" for a soft one), or its real-time mode for strength.

**Wi-Fi:** it joins any hotspot named `pingpong-...` with the password `pingpong2026` (the same
the racket phone uses) and finds the host by itself. Power saving is off, so no extra delay.

**No compass on the MPU6050:** the host then goes by the ready hold (`RED_FACES_ME_AT_READY` in
the sketch: set it to `true` if you hold the red face towards you at the ready). A BNO085 or
ICM-20948 has a compass; send it in bytes 47–58 of the Motion message (zero now).
