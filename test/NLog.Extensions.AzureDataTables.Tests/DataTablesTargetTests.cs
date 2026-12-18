using System;
using System.Linq;
using Azure.Data.Tables;
using NLog.Targets;
using Xunit;

namespace NLog.Extensions.AzureTableStorage.Tests
{
    public class DataTablesTargetTests
    {
        [Fact]
        public void SingleLogEventTest()
        {
            var logFactory = new LogFactory();
            var logConfig = new Config.LoggingConfiguration(logFactory);
            logConfig.Variables["ConnectionString"] = nameof(DataTablesTargetTests);
            var cloudTableService = new CloudTableServiceMock();
            var queueStorageTarget = new DataTablesTarget(cloudTableService);
            queueStorageTarget.ConnectionString = "${var:ConnectionString}";
            queueStorageTarget.TableName = "${logger}";
            queueStorageTarget.PartitionKey = "${logger}";
            queueStorageTarget.Layout = "${message}";
            logConfig.AddRuleForAllLevels(queueStorageTarget);
            logFactory.Configuration = logConfig;
            logFactory.GetLogger("test").Info("Hello World");
            logFactory.Flush();
            Assert.Equal(nameof(DataTablesTargetTests), cloudTableService.ConnectionString);
            Assert.Single(cloudTableService.BatchExecuted);   // One queue
            Assert.Equal("test", cloudTableService.PeekLastAdded("test").First().PartitionKey);
        }

        [Fact]
        public void MultiplePartitionKeysTest()
        {
            var logFactory = new LogFactory();
            var logConfig = new Config.LoggingConfiguration(logFactory);
            logConfig.Variables["ConnectionString"] = nameof(DataTablesTargetTests);
            var cloudTableService = new CloudTableServiceMock();
            var queueStorageTarget = new DataTablesTarget(cloudTableService);
            queueStorageTarget.ConnectionString = "${var:ConnectionString}";
            queueStorageTarget.TableName = "${logger}";
            queueStorageTarget.Layout = "${message}";
            logConfig.AddRuleForAllLevels(queueStorageTarget);
            logFactory.Configuration = logConfig;
            for (int i = 0; i < 50; ++i)
            {
                logFactory.GetLogger("Test1").Info("Hello");
                logFactory.GetLogger("Test2").Debug("Goodbye");
            }
            logFactory.Flush();
            Assert.Equal(2, cloudTableService.BatchExecuted.Count);   // Two partitions
            Assert.Equal(50, cloudTableService.PeekLastAdded("Test1").Count());
            Assert.Equal(50, cloudTableService.PeekLastAdded("Test2").Count());
        }

        [Fact]
        public void SameTableSharesSinglePartitionKeyTest()
        {
            var logFactory = new LogFactory();
            var logConfig = new Config.LoggingConfiguration(logFactory);
            var cloudTableService = new CloudTableServiceMock();
            var target = new DataTablesTarget(cloudTableService);
            target.ConnectionString = nameof(DataTablesTargetTests);
            target.TableName = "Logs";
            target.Layout = "${message}";
            target.TaskDelayMilliseconds = 60_000;  // drain deterministically on Flush()
            logConfig.AddRuleForAllLevels(target);
            logFactory.Configuration = logConfig;
            var fixedUtc = new DateTime(2026, 12, 15, 21, 30, 0, DateTimeKind.Utc);
            var logger1 = logFactory.GetLogger("Test1");
            var logger2 = logFactory.GetLogger("Test2");
            for (int i = 0; i < 50; ++i)
            {
                logger1.Log(new LogEventInfo(LogLevel.Info, "Test1", "Hello") { TimeStamp = fixedUtc });
                logger2.Log(new LogEventInfo(LogLevel.Debug, "Test2", "Goodbye") { TimeStamp = fixedUtc });
            }
            logFactory.Flush();
            var entities = cloudTableService.PeekLastAdded("Logs").ToList();
            Assert.Equal(100, entities.Count);
            Assert.StartsWith("20261215-21", Assert.Single(entities.Select(e => e.PartitionKey).Distinct()));
        }

        [Fact]
        public void DefaultPartitionKeySplitsAcrossUtcHoursTest()
        {
            var logFactory = new LogFactory();
            var logConfig = new Config.LoggingConfiguration(logFactory);
            var cloudTableService = new CloudTableServiceMock();
            var target = new DataTablesTarget(cloudTableService);
            target.ConnectionString = nameof(DataTablesTargetTests);
            target.TableName = "Logs";
            target.Layout = "${message}";
            target.TaskDelayMilliseconds = 60_000;  // deliver both events in a single batch call
            logConfig.AddRuleForAllLevels(target);
            logFactory.Configuration = logConfig;

            var logger = logFactory.GetLogger("Test");
            logger.Log(new LogEventInfo(LogLevel.Info, "Test", "before") { TimeStamp = new DateTime(2026, 12, 15, 21, 59, 59, DateTimeKind.Utc) });
            logger.Log(new LogEventInfo(LogLevel.Info, "Test", "after") { TimeStamp = new DateTime(2026, 12, 15, 22, 0, 0, DateTimeKind.Utc) });
            logFactory.Flush();

            var batches = cloudTableService.GetBatches("Logs");
            Assert.Equal(2, batches.Count);
            var partitionKeys = batches.Select(b => Assert.Single(b).PartitionKey).OrderBy(k => k).ToList();
            Assert.StartsWith("20261215-21", partitionKeys[0]);
            Assert.StartsWith("20261215-22", partitionKeys[1]);
        }

        [Fact]
        public void DynamicTableEntityTest()
        {
            var logFactory = new LogFactory();
            var logConfig = new Config.LoggingConfiguration(logFactory);
            logConfig.Variables["ConnectionString"] = nameof(DataTablesTargetTests);
            var cloudTableService = new CloudTableServiceMock();
            var queueStorageTarget = new DataTablesTarget(cloudTableService);
            queueStorageTarget.ContextProperties.Add(new TargetPropertyWithContext("ThreadId", "${threadid}"));
            queueStorageTarget.ConnectionString = "${var:ConnectionString}";
            queueStorageTarget.TableName = "${logger}";
            queueStorageTarget.Layout = "${message}";
            logConfig.AddRuleForAllLevels(queueStorageTarget);
            logFactory.Configuration = logConfig;
            logFactory.GetLogger("Test").Info("Hello");
            logFactory.Flush();
            Assert.Single(cloudTableService.BatchExecuted);
            var firstEntity = cloudTableService.PeekLastAdded("Test").Cast<TableEntity>().First();
            Assert.NotEqual(DateTime.MinValue, firstEntity["LogTimeStamp"]);
            Assert.Equal(System.Threading.Thread.CurrentThread.ManagedThreadId.ToString(), firstEntity["ThreadId"].ToString());
        }

        [Fact]
        public void DynamicTableEntityOverrideTimestampTest()
        {
            var logFactory = new LogFactory();
            var logConfig = new Config.LoggingConfiguration(logFactory);
            logConfig.Variables["ConnectionString"] = nameof(DataTablesTargetTests);
            var cloudTableService = new CloudTableServiceMock();
            var queueStorageTarget = new DataTablesTarget(cloudTableService);
            queueStorageTarget.ContextProperties.Add(new TargetPropertyWithContext("LogTimeStamp", "${shortdate}"));
            queueStorageTarget.ConnectionString = "${var:ConnectionString}";
            queueStorageTarget.TableName = "${logger}";
            queueStorageTarget.Layout = "${message}";
            logConfig.AddRuleForAllLevels(queueStorageTarget);
            logFactory.Configuration = logConfig;
            logFactory.GetLogger("Test").Info("Hello");
            logFactory.Flush();
            Assert.Single(cloudTableService.BatchExecuted);
            var firstEntity = cloudTableService.PeekLastAdded("Test").Cast<TableEntity>().First();
            Assert.Equal(DateTime.Now.Date.ToString("yyyy-MM-dd"), firstEntity["LogTimeStamp"]);
        }
    }
}
