# IPS Tool 标签参数查询与批量设置


地图地址:http://192.168.110.254:8080/#/tool/map/devices/?buildingId=1&mapId=2

适用环境：本机局域网 Nooploop IPS Tool（示例 `http://192.168.110.254:8080`）。  
地图页示例：`/#/tool/map/devices/?buildingId=1&mapId=2`

API 前缀一律：`http://<IPS主机>:8080/api/v1`

---

## 目标参数（当前场测约定）

| 页面项 | 接口字段 | 目标值 | 说明 |
|--------|----------|--------|------|
| 发射功率 | `TagParam.txPower` | `66` | UI 最高档（0–66） |
| 运动到静止状态延迟 | `TagDeviceParam.quietSleepDelay` | `7` | 枚举：0=60s … **7=600s** |
| 动态定位频率 | `TagParam.frequency` | `50` | 1–50Hz |
| 静态定位周期 | `TagParam.staticFrequency` | `1` | 秒 |
| 典型场景 → 高速模式 | `maxAcceleration` + `filterDuration` | `[3,3,0.1]` + `0` | 高速：机动性高、延迟低（`smoothWindows=0`） |

`quietSleepDelay` 枚举对照：

| UI | 值 |
|----|----|
| 60s | 0 |
| 1s | 1 |
| 5s | 2 |
| 10s | 3 |
| 30s | 4 |
| 120s | 5 |
| 300s | 6 |
| **600s** | **7** |

高速模式（`speedMode=3`）在网页端会自动写成：

- `maxAcceleration = [3, 3, 0.1]`
- `smoothWindows = 0` → 实际下发 `filterDuration = smoothWindows / max(frequency, staticFrequency)`，高速时为 `0`

---

## 设备类型说明

| type | 含义 |
|------|------|
| 4 | 基站 Anchor |
| 5 | 标签 Tag |
| 6 | Gateway |

注意：

- **全库标签**：`GET /devices` 里 `type=5`（可能含离线历史标签）。
- **当前地图**：`GET /map_devices/{mapId}?buildingId=` 通常只有基站（type=4），标签坐标不在这份列表里。
- 改参数一般对 **全库 type=5**；若只要在线标签，先按 `online=true` 过滤。

---

## 1. 列出标签

```http
GET /api/v1/devices
```

响应 `data.records[]`：取 `type == 5` 即为标签（含 `uid` / `name` / `online`）。

---

## 2. 查询单个标签当前参数

```http
GET /api/v1/devices/{uid}
```

关注：

- `data.params[]` 中 `name == "TagParam"` → `param`
- `data.shadows[]` 中 `name == "TagDeviceParam"` → `desired`（或 `reported`）

示例字段：

```json
{
  "params": [
    {
      "name": "TagParam",
      "param": {
        "txPower": 66,
        "frequency": 50,
        "staticFrequency": 1,
        "maxAcceleration": [3, 3, 0.1],
        "filterDuration": 0
      }
    }
  ],
  "shadows": [
    {
      "name": "TagDeviceParam",
      "desired": { "quietSleepDelay": 7 }
    }
  ]
}
```

---

## 3. 批量改参（推荐）

### 3.1 TagParam（功率 / 频率 / 机动性等）

```http
PUT /api/v1/params/TagParam/batch
Content-Type: application/json
```

```json
{
  "uids": ["132aaabd1d58f72a", "a4b29f01bb83602d"],
  "fields": {
    "txPower": 66,
    "frequency": 50,
    "staticFrequency": 1,
    "maxAcceleration": [3, 3, 0.1],
    "filterDuration": 0
  },
  "emptyAsAll": false,
  "deviceType": "tag"
}
```

成功：`{"code":0,"message":"OK",...}`

### 3.2 TagDeviceParam（运动→静止延迟）

```http
PUT /api/v1/shadows/TagDeviceParam/batch
Content-Type: application/json
```

```json
{
  "uids": ["132aaabd1d58f72a", "a4b29f01bb83602d"],
  "fields": {
    "quietSleepDelay": 7
  },
  "emptyAsAll": false,
  "deviceType": "tag"
}
```

---

## 4. 单个标签改参（备用）

### TagParam

```http
PUT /api/v1/devices/{uid}/params/TagParam
Content-Type: application/json
```

```json
{
  "param": {
    "txPower": 66,
    "frequency": 50,
    "staticFrequency": 1,
    "maxAcceleration": [3, 3, 0.1],
    "filterDuration": 0
  },
  "fields": ["txPower", "frequency", "staticFrequency", "maxAcceleration", "filterDuration"]
}
```

说明：实操时可先 `GET` 出完整 `TagParam.param`，再合并要改的字段后整包写回，避免丢掉其它项（如 `expectHeight`）。

### TagDeviceParam shadow

```http
PUT /api/v1/devices/{uid}/shadows/TagDeviceParam
Content-Type: application/json
```

```json
{
  "desired": { "quietSleepDelay": 7 },
  "fields": ["quietSleepDelay"]
}
```

---

## 5. 一键检查 + 批量对齐（Python 示例）

```python
import json
import urllib.request

BASE = "http://192.168.110.254:8080/api/v1"

WANT_PARAM = {
    "txPower": 66,
    "frequency": 50,
    "staticFrequency": 1,
    "maxAcceleration": [3, 3, 0.1],
    "filterDuration": 0,
}
WANT_SHADOW = {"quietSleepDelay": 7}  # 600s


def api(method, path, body=None):
    data = None
    headers = {}
    if body is not None:
        data = json.dumps(body).encode()
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(BASE + path, data=data, headers=headers, method=method)
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r)


def check(det):
    tp = next((p["param"] for p in det.get("params") or [] if p.get("name") == "TagParam"), {})
    td = next(((s.get("desired") or {}) for s in det.get("shadows") or [] if s.get("name") == "TagDeviceParam"), {})
    bad = []
    for k, v in WANT_PARAM.items():
        if tp.get(k) != v:
            bad.append(f"{k}={tp.get(k)} want={v}")
    if td.get("quietSleepDelay") != 7:
        bad.append(f"quietSleepDelay={td.get('quietSleepDelay')} want=7")
    return bad, tp, td


tags = [d for d in api("GET", "/devices")["data"]["records"] if d.get("type") == 5]
need = []
for t in tags:
    det = api("GET", f"/devices/{t['uid']}")["data"]
    bad, tp, td = check(det)
    print(det.get("name"), "online=", det.get("online"), "OK" if not bad else bad)
    if bad:
        need.append(det["uid"])

if need:
    api("PUT", "/params/TagParam/batch", {
        "uids": need,
        "fields": WANT_PARAM,
        "emptyAsAll": False,
        "deviceType": "tag",
    })
    api("PUT", "/shadows/TagDeviceParam/batch", {
        "uids": need,
        "fields": WANT_SHADOW,
        "emptyAsAll": False,
        "deviceType": "tag",
    })
    print("updated", need)
```

---

## 6. 相关其它接口（顺带）

| 用途 | 方法 | 路径 |
|------|------|------|
| 地图设备（多为基站） | GET | `/map_devices/{mapId}?buildingId={id}` |
| 实时位置 WS | WS | `ws://<主机>:8080/api/v1/ws`（需带浏览器式 `Origin`/`Referer`，否则可能只有 Ping） |

Unity 侧对接见同目录 `对接说明.md`。比分牌设置面板「系统设置」页的「一键批量设置所有标签」即按上文目标参数调用第 3 节两个批量接口（`UwbIpsTagParams.cs`），标签列表用 `GET /devices?deviceType=5&page=N&pageSize=100` 翻页取全。

---

## 7. 注意

1. 离线标签写入后，服务端 `params`/`desired` 会更新；设备上线后才会真正生效，必要时在网页标签详情点同步/刷新。
2. `emptyAsAll: true` 时可能对「空 uids」解释为全部设备，批量脚本请显式传 `uids` 且 `emptyAsAll: false`。
3. 主机 IP 随现场变化；改 `BASE` 即可。
