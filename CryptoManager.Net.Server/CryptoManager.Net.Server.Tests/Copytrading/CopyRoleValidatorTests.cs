using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Services;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyRoleValidatorTests
    {
        [Test]
        public void ValidateMaster_NoExistingUsages_Passes()
        {
            var result = CopyRoleValidator.ValidateMaster(1, null, []);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateMaster_AccountAlreadyChildElsewhere_Rejects()
        {
            var usages = new[] { new AccountRoleUsage(1, CopyRole.Child, 5, "Other Group") };

            var result = CopyRoleValidator.ValidateMaster(1, null, usages);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Message, Does.Contain("Other Group"));
        }

        [Test]
        public void ValidateMaster_AccountAlreadyMasterOfDifferentGroup_Rejects()
        {
            var usages = new[] { new AccountRoleUsage(1, CopyRole.Master, 5, "Other Group") };

            var result = CopyRoleValidator.ValidateMaster(1, 6, usages);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateMaster_AccountAlreadyMasterOfSameGroup_Passes()
        {
            var usages = new[] { new AccountRoleUsage(1, CopyRole.Master, 5, "This Group") };

            var result = CopyRoleValidator.ValidateMaster(1, 5, usages);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateChild_MasterEqualsChild_Rejects()
        {
            var result = CopyRoleValidator.ValidateChild(1, 5, masterAccountId: 1, []);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateChild_AccountAlreadyMasterAnywhere_Rejects()
        {
            var usages = new[] { new AccountRoleUsage(2, CopyRole.Master, 9, "Master Group") };

            var result = CopyRoleValidator.ValidateChild(2, 5, masterAccountId: 1, usages);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Message, Does.Contain("Master Group"));
        }

        [Test]
        public void ValidateChild_AccountAlreadyChildOfDifferentGroup_Rejects()
        {
            var usages = new[] { new AccountRoleUsage(2, CopyRole.Child, 9, "Other Group") };

            var result = CopyRoleValidator.ValidateChild(2, 5, masterAccountId: 1, usages);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateChild_AccountAlreadyChildOfSameGroup_Passes()
        {
            var usages = new[] { new AccountRoleUsage(2, CopyRole.Child, 5, "This Group") };

            var result = CopyRoleValidator.ValidateChild(2, 5, masterAccountId: 1, usages);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateChild_FreshAccount_Passes()
        {
            var result = CopyRoleValidator.ValidateChild(2, 5, masterAccountId: 1, []);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateChild_NoRoleConflicts_MultipleUnrelatedGroups_Passes()
        {
            var usages = new[]
            {
                new AccountRoleUsage(10, CopyRole.Master, 1, "Group A"),
                new AccountRoleUsage(11, CopyRole.Child, 1, "Group A"),
                new AccountRoleUsage(12, CopyRole.Master, 2, "Group B"),
            };

            var result = CopyRoleValidator.ValidateChild(20, 3, masterAccountId: 21, usages);

            Assert.That(result, Is.Null);
        }
    }
}
