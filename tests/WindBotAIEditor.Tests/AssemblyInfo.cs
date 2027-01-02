using Xunit;

// CardDatabase.Instance 는 프로세스 전역 싱글턴이므로 테스트 병렬 실행을 끈다 (CDB 고정 로드 결정성).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
