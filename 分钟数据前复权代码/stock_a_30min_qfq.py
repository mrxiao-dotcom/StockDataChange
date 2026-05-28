import pandas as pd
import zipfile
import os
import shutil
from tqdm import tqdm

# ================================
#  前复权处理
# ================================
def adjust_minute_data(df, daily_factor, latest_factor):
    # 前复权比例（统一基准）
    factor = daily_factor / latest_factor

    price_cols = ["开盘价", "收盘价", "最高价", "最低价"]
    for col in price_cols:
        df[col] = df[col] * factor

    # 复权后再算涨幅
    df["涨幅"] = df["收盘价"].pct_change().fillna(0) * 100
    df["振幅"] = ((df["最高价"] - df["最低价"]) / df["最低价"]).fillna(0) * 100

    # 最终展示再 round
    df[price_cols] = df[price_cols].round(2)
    df["涨幅"] = df["涨幅"].round(2)
    df["振幅"] = df["振幅"].round(2)

    return df[
        ["时间", "代码", "名称", *price_cols, "成交量", "成交额", "涨幅", "振幅"]
    ]

# ================================
#  解析 ts_code
# ================================
def parse_ts_code(stock_file: str) -> str:
    base = os.path.splitext(stock_file)[0]
    if base.startswith("sh"):
        return base[2:] + ".SH"
    elif base.startswith("sz"):
        return base[2:] + ".SZ"
    elif base.startswith("bj"):
        return base[2:] + ".BJ"
    else:
        raise ValueError(f"无法识别的文件名格式: {stock_file}")

# ================================
#  ZIP 处理
# ================================
def process_zip(zip_path, out_dir):
    """
    处理单个分钟 ZIP 文件，自动根据压缩包内的股票查找复权因子
    """
    zip_name = os.path.basename(zip_path)
    new_zip_path = os.path.join(out_dir, zip_name.replace(".zip", "_qfq.zip"))

    if os.path.exists(new_zip_path):
        tqdm.write(f"⏩ 已存在: {new_zip_path}")
        return new_zip_path

    trade_date = zip_name.split("_")[0]  # 文件名格式: 20250711_30min.zip
    tmp_dir = os.path.join(out_dir, "tmp")
    os.makedirs(tmp_dir, exist_ok=True)

    with zipfile.ZipFile(zip_path) as z:
        stock_files = [f for f in z.namelist() if f.endswith(".csv")]

        for stock_file in tqdm(stock_files, desc=f"处理 {zip_name}", leave=False):
            ts_code = parse_ts_code(stock_file)

            factor_file = f"data/复权因子_前复权/{ts_code}.csv"
            if not os.path.exists(factor_file):
                tqdm.write(f"⚠️ 缺少复权因子: {factor_file}")
                continue

            factors = pd.read_csv(factor_file, dtype={"交易日期": str})

            # 当日复权因子
            row = factors[factors["交易日期"] == trade_date]
            if row.empty:
                tqdm.write(f"⚠️ {ts_code} 在 {trade_date} 没有复权因子")
                continue
            daily_factor = row.iloc[0]["复权因子"]

            # 最新复权因子
            latest_factor = factors.sort_values("交易日期", ascending=False).iloc[0]["复权因子"]

            # 读取分钟数据
            with z.open(stock_file) as f:
                df = pd.read_csv(f)

            # 前复权
            df_adj = adjust_minute_data(df, daily_factor, latest_factor)

            # 写入临时目录
            out_path = os.path.join(tmp_dir, stock_file)
            df_adj.to_csv(out_path, index=False, encoding="utf-8-sig")

    # 重新打包
    with zipfile.ZipFile(new_zip_path, "w", compression=zipfile.ZIP_DEFLATED) as z_out:
        for file in os.listdir(tmp_dir):
            z_out.write(os.path.join(tmp_dir, file), arcname=file)

    shutil.rmtree(tmp_dir)
    return new_zip_path

# ================================
#  主流程
# ================================
def main():
    in_dir = "data/A股_分时数据/30分钟"
    out_dir = "data/A股_分时数据/30分钟_前复权"
    os.makedirs(out_dir, exist_ok=True)

    zip_files = [os.path.join(in_dir, f) for f in os.listdir(in_dir) if f.endswith(".zip")]
    zip_files.sort()

    for zip_path in tqdm(zip_files, desc="处理压缩包(前复权)", unit="包"):
        new_zip = process_zip(zip_path, out_dir)
        tqdm.write(f"✅ 已生成: {new_zip}")

if __name__ == "__main__":
    main()
