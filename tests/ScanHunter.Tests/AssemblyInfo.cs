// 画像処理のテストがCPUを使い切ると、並んで走る通信のテストが接続の時間切れになる
[assembly: CollectionBehavior(DisableTestParallelization = true)]
