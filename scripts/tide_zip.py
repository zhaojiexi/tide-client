"""Build a reproducible ZIP for the public Windows download."""
from io import BytesIO
from zipfile import ZIP_STORED, ZipFile, ZipInfo

_GUIDE = """潮汐海斗 · Windows 64 位版

请先将压缩包完整解压到固定的可写文件夹，再双击「潮汐海斗.exe」。
请勿直接在压缩包中运行。客户端需要 Microsoft Edge WebView2 运行时。

首次运行默认开启当前用户的开机自动启动。可在右上角齿轮 →「数据与设置」中取消勾选「开机自动启动」。
如需移动程序，请先关闭开机启动，移动后再按需开启。

实战识别默认开启。第三方实战标注可能违反游戏规则，存在账号受限风险。
建议在启动游戏前进入「局内浮窗」关闭「实战识别」，仅使用本地查询和预览。
"""


def build_zip(exe: bytes) -> bytes:
    # The EXE already contains compressed resources. Storing the bytes avoids
    # changes in output across zlib versions, platforms and runner time zones.
    stream = BytesIO()
    with ZipFile(stream, "w", compression=ZIP_STORED) as archive:
        guide = _GUIDE.replace("\n", "\r\n").encode("utf-8-sig")
        for name, body in (("潮汐海斗.exe", exe), ("中文使用说明.txt", guide)):
            entry = ZipInfo(name, date_time=(2000, 1, 1, 0, 0, 0))
            entry.create_system = 0
            entry.external_attr = 0x20
            archive.writestr(entry, body)
    return stream.getvalue()
