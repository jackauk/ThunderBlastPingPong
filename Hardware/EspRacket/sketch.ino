// ESP32 racket for Thunder Blast Ping Pong.
//
// An ESP32 with an MPU6050 motion sensor on a real racket, standing in for the racket phone:
// it joins the host's Wi-Fi, finds the match by itself and sends the same Motion messages the
// phone does (PhoneProtocol.cs), so the host treats it as the racket phone. On each hit the host
// sends Vibrate: the buzz pin drives a vibration motor (in Wokwi, an LED: brighter = harder).
//
// Wi-Fi:  a real build joins any hotspot named "pingpong-..." (password pingpong2026) and finds
//         the host by its announcements. In Wokwi it joins "Wokwi-GUEST" and sends to the PC
//         running the game at host.wokwi.internal (needs Wokwi's private gateway, see README).
// Sensor: MPU6050 on I2C (SDA 21, SCL 22), read directly (no library). Mount it with its Y axis
//         along the handle towards the head and its Z axis out of the red (forehand) face: the
//         racket's axes are then the phone's (x right, y the nose, z out of the screen = red).
// Buzz:   GPIO 25 (PWM): MOSFET + ERM motor, or an LED in Wokwi. (A DRV2605L + LRA: see README.)
// Button: GPIO 4 to GND: "centre now" (the middle is also taken by itself, as with the phone).

#include <WiFi.h>
#include <WiFiUdp.h>
#include <Wire.h>

// ---------------------------------------------------------------- settings

const char *HOTSPOT_PREFIX = "pingpong-";
const char *HOTSPOT_PASSWORD = "pingpong2026";
const char *SIM_SSID = "Wokwi-GUEST";            // Wokwi's simulated Wi-Fi (no password)
const char *SIM_HOST = "host.wokwi.internal";    // the PC running the game, seen from Wokwi
const char *NAME = "ESP32 racket";

const uint16_t GAME_PORT = 47810, DISCOVERY_PORT = 47811, MY_PORT = 47812;
const int SEND_HZ = 100;                         // Motion messages a second
const int BUZZ_PIN = 25, CENTRE_PIN = 4;
const uint8_t MPU = 0x68;

// The racket's ready hold has the red face towards the player (as "I hold the screen towards
// me" on the phone): the host's guess of where the table is, used when it has no compass.
const bool RED_FACES_ME_AT_READY = false;

// ---------------------------------------------------------------- protocol (PhoneProtocol.cs)

const uint8_t START = 0xA5;
enum : uint8_t { T_MOTION = 1, T_VIBRATE = 2, T_STATUS = 3, T_HELLO = 4, T_PING = 5, T_PONG = 6 };
enum : uint8_t { F_CALIBRATE = 1, F_SWAP_ACROSS = 2, F_SWAP_UPDOWN = 4, F_SWAP_FLICK = 8 };
const int MOTION_SIZE = 59;

struct V3 { float x, y, z; };
static V3 operator+(V3 a, V3 b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
static V3 operator-(V3 a, V3 b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
static V3 operator*(V3 a, float s) { return {a.x * s, a.y * s, a.z * s}; }
static float dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
static V3 cross(V3 a, V3 b) { return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x}; }
static float len(V3 a) { return sqrtf(dot(a, a)); }

WiFiUDP game, discovery;
IPAddress host;
bool haveHost = false, simulated = false;
uint32_t hostHeard = 0, lastSend = 0, lastHello = 0, lastAsk = 0, buzzUntil = 0, lastMicros = 0;
V3 gravity = {0, -9.81f, 0};    // pointing down, in the racket's axes (as Godot gives it)
float turnSum = 0;              // radians turned about the vertical, summed here
uint8_t calibrateFrames = 0;

// ---------------------------------------------------------------- sensor

void mpuWrite(uint8_t reg, uint8_t value) {
  Wire.beginTransmission(MPU);
  Wire.write(reg);
  Wire.write(value);
  Wire.endTransmission();
}

void mpuStart() {
  mpuWrite(0x6B, 0x00);  // wake up
  mpuWrite(0x1A, 0x03);  // low-pass about 44 Hz
  mpuWrite(0x1B, 0x18);  // gyro +-2000 deg/s
  mpuWrite(0x1C, 0x10);  // accel +-8 g
}

// Accel in m/s^2 (the sensor's reading: +9.81 on the axis pointing up when still), gyro in rad/s.
bool mpuRead(V3 &accel, V3 &gyro) {
  Wire.beginTransmission(MPU);
  Wire.write(0x3B);
  if (Wire.endTransmission(false) != 0 || Wire.requestFrom((int)MPU, 14) != 14)
    return false;
  int16_t raw[7];
  for (int i = 0; i < 7; i++)
    raw[i] = (int16_t)((Wire.read() << 8) | Wire.read());
  const float a = 9.80665f / 4096.0f;                 // +-8 g
  const float g = (2000.0f / 32768.0f) * DEG_TO_RAD;  // +-2000 deg/s
  accel = {raw[0] * a, raw[1] * a, raw[2] * a};
  gyro = {raw[4] * g, raw[5] * g, raw[6] * g};
  return true;
}

// ---------------------------------------------------------------- buzz

void buzzSetup() {
#if ESP_ARDUINO_VERSION_MAJOR >= 3
  ledcAttach(BUZZ_PIN, 20000, 8);
#else
  ledcSetup(0, 20000, 8);
  ledcAttachPin(BUZZ_PIN, 0);
#endif
}

void buzzLevel(int duty) {
#if ESP_ARDUINO_VERSION_MAJOR >= 3
  ledcWrite(BUZZ_PIN, duty);
#else
  ledcWrite(0, duty);
#endif
}

// A coin motor does not start below about half power: the weakest buzz starts there.
void buzz(int ms, float strength) {
  buzzLevel(120 + (int)(135 * constrain(strength, 0.0f, 1.0f)));
  buzzUntil = millis() + ms;
}

// ---------------------------------------------------------------- Wi-Fi

void joinWifi() {
  WiFi.mode(WIFI_STA);
  Serial.println("Looking for a pingpong-... hotspot");
  while (WiFi.status() != WL_CONNECTED) {
    int found = WiFi.scanNetworks();
    String pick = "";
    for (int i = 0; i < found; i++) {
      String ssid = WiFi.SSID(i);
      if (ssid.startsWith(HOTSPOT_PREFIX)) { pick = ssid; simulated = false; break; }
      if (ssid == SIM_SSID) { pick = ssid; simulated = true; }
    }
    if (pick == "") {
      Serial.println("  none yet: switch on the host phone's hotspot (pingpong-..., pingpong2026)");
      delay(2000);
      continue;
    }
    Serial.printf("  joining %s\n", pick.c_str());
    if (simulated)
      WiFi.begin(SIM_SSID, "", 6);
    else
      WiFi.begin(pick.c_str(), HOTSPOT_PASSWORD);
    for (int i = 0; i < 40 && WiFi.status() != WL_CONNECTED; i++)
      delay(250);
  }
  Serial.printf("Wi-Fi: %s, %s\n", WiFi.SSID().c_str(), WiFi.localIP().toString().c_str());
  WiFi.setSleep(false);  // no power saving: it would add tens of ms now and then
  game.begin(MY_PORT);
  discovery.begin(DISCOVERY_PORT);
  if (simulated && WiFi.hostByName(SIM_HOST, host)) {
    haveHost = true;
    hostHeard = millis();
    Serial.printf("Host (simulation): %s\n", host.toString().c_str());
  }
}

void sendFrame(uint8_t type, const uint8_t *payload, uint8_t length) {
  if (!haveHost)
    return;
  game.beginPacket(host, GAME_PORT);
  game.write(START);
  game.write(type);
  game.write(length);
  game.write(payload, length);
  game.endPacket();
}

// The host announcing itself ("TBPP!name"), or answering our question.
void readDiscovery() {
  int size = discovery.parsePacket();
  if (size <= 0)
    return;
  char text[80];
  int n = discovery.read((uint8_t *)text, sizeof(text) - 1);
  text[max(n, 0)] = 0;
  if (strncmp(text, "TBPP!", 5) != 0)
    return;
  if (!haveHost || host != discovery.remoteIP())
    Serial.printf("Host found: %s at %s\n", text + 5, discovery.remoteIP().toString().c_str());
  host = discovery.remoteIP();
  haveHost = true;
  hostHeard = millis();
}

// "Where is the host?" to every phone on the network, each second until it answers.
void askForHost() {
  if (simulated || (haveHost && millis() - hostHeard < 3000) || millis() - lastAsk < 1000)
    return;
  lastAsk = millis();
  for (IPAddress to : {IPAddress(255, 255, 255, 255), WiFi.broadcastIP()}) {
    discovery.beginPacket(to, DISCOVERY_PORT);
    discovery.write((const uint8_t *)"TBPP?", 5);
    discovery.endPacket();
  }
}

// The host's messages: Vibrate (buzz), Ping (straight back as Pong), Status (the score).
void readGame() {
  int size;
  while ((size = game.parsePacket()) > 0) {
    uint8_t data[256];
    int n = game.read(data, sizeof(data));
    hostHeard = millis();
    for (int i = 0; i + 3 <= n;) {
      if (data[i] != START) { i++; continue; }
      uint8_t type = data[i + 1], length = data[i + 2];
      if (i + 3 + length > n)
        break;
      const uint8_t *p = data + i + 3;
      if (type == T_VIBRATE && length >= 3)
        buzz(p[0] | (p[1] << 8), p[2] / 255.0f);
      else if (type == T_PING)
        sendFrame(T_PONG, p, length);
      else if (type == T_STATUS)
        Serial.printf("Host: %.*s\n", length, (const char *)p);
      i += 3 + length;
    }
  }
}

// ---------------------------------------------------------------- motion

void putFloat(uint8_t *p, int at, float f) { memcpy(p + at, &f, 4); }

void sendMotion(V3 gyro, V3 down, float seconds) {
  uint8_t p[MOTION_SIZE] = {0};
  float head[6] = {gravity.x, gravity.y, gravity.z, gyro.x, gyro.y, gyro.z};
  for (int i = 0; i < 6; i++)
    putFloat(p, i * 4, head[i]);
  uint8_t flags = RED_FACES_ME_AT_READY ? F_SWAP_UPDOWN : 0;
  if (calibrateFrames > 0) {
    flags |= F_CALIBRATE;
    calibrateFrames--;
  }
  p[24] = flags;
  float tail[5] = {down.x, down.y, down.z, seconds, turnSum};  // Accel (gravity included, pointing as gravity does), At, Turn
  for (int i = 0; i < 5; i++)
    putFloat(p, 25 + i * 4, tail[i]);
  p[45] = 50;  // left / right speed 1x
  p[46] = 50;  // (height: not used)
  // 47..58: compass, none on an MPU6050 (zero: the host goes by the grip instead)
  sendFrame(T_MOTION, p, MOTION_SIZE);
}

// ---------------------------------------------------------------- main

void setup() {
  Serial.begin(115200);
  pinMode(CENTRE_PIN, INPUT_PULLUP);
  buzzSetup();
  Wire.begin(21, 22);
  Wire.setClock(400000);
  mpuStart();
  joinWifi();
  lastMicros = micros();
}

void loop() {
  readDiscovery();
  askForHost();
  readGame();
  if (buzzUntil && (int32_t)(millis() - buzzUntil) >= 0) {
    buzzLevel(0);
    buzzUntil = 0;
  }
  if (digitalRead(CENTRE_PIN) == LOW)
    calibrateFrames = 3;

  if (micros() - lastSend < 1000000UL / SEND_HZ)
    return;
  lastSend = micros();
  V3 accel, gyro;
  if (!mpuRead(accel, gyro))
    return;
  uint32_t now = micros();
  float dt = (now - lastMicros) / 1e6f;
  lastMicros = now;

  // The sensor reads the push holding it up (+9.81 upward when still); the game wants gravity
  // pointing down, as Android gives it: gravity follows the gyroscope's turn (a fixed direction
  // seen from a turning racket moves by -turn x it) and settles slowly onto the reading, so a
  // swing's push does not tip it.
  V3 down = accel * -1.0f;
  gravity = gravity - cross(gyro, gravity) * dt;
  gravity = gravity + (down - gravity) * 0.02f;
  float g = len(gravity);
  if (g > 1.0f)
    gravity = gravity * (9.80665f / g);
  turnSum += dot(gyro, gravity * (-1.0f / 9.80665f)) * dt;

  sendMotion(gyro, down, millis() / 1000.0f);
  if (millis() - lastHello > 1000) {
    lastHello = millis();
    sendFrame(T_HELLO, (const uint8_t *)NAME, strlen(NAME));
  }
}
